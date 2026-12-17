using System.Globalization;
using System.Text;

namespace PanGenMac.Core;

public static class PanGenVersion
{
    public const string Version = "2.0-beta.2";
    public const string Product = "PanGen for Mac";
    public const string Publisher = "Panhead Industries";
    public const string Untested = "UNTESTED ON REAL MAC HARDWARE";
    public const string EngineVersion = "v26.12.4";
}

public readonly record struct Size2(int W, int H)
{
    public long Area => (long)W * H;
    public override string ToString() => $"{W}x{H}";
}

public readonly record struct Placement(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;
    public long Area => (long)Width * Height;
    public Size2 Size => new(Width, Height);
}

public static class Prompts
{
    public const string Trigger =
        "Outpaint the image: replace the solid gray areas with a seamless continuation of the scene, keeping the existing picture unchanged.";

    public const string BackgroundPrompt =
        "the same scene and background continuing naturally in every direction, matching the exact location, architecture, landscape, furniture, surfaces, colors, lighting, shadows, perspective, focus, depth of field, and photographic grain, realistic geometry and scale, plain uncluttered continuation, no unrelated objects, text, logos, or repeated elements";

    public const string OldBackgroundPrompt =
        "the same empty background continuing naturally in every direction, matching the exact location, architecture, landscape, furniture, surfaces, colors, lighting, shadows, perspective, focus, depth of field, and photographic grain, realistic geometry and scale, plain uncluttered continuation, no unrelated objects, text, logos, or repeated elements";

    public const string EdgeCompletion =
        "Continue anything cut off by an edge -- people and body parts, hair, clothing, animals, objects, furniture, plants, buildings and landscape -- only as far as it would really go, at the same scale, pose, materials, colours, lighting and perspective. The extra frame is more surroundings: never stretch or enlarge a subject to fill it, and leave no flat cut, stump or ghost. People and animals keep correct anatomy, the right number of separate limbs and natural limb length; hands and feet are complete when in frame, otherwise they leave it naturally. Add no accessories or clothing details that are not visible, and merge nothing into the surroundings. Otherwise plain continuation only, with no new or duplicated people, faces, hands, objects or buildings.";

    public const string TrainingRoute = "qwen-training-prompt";
    public const string OriginalRoute = "qwen-current";

    /// Training prompt: blank or the exact untouched UI prefill (current or old,
    /// after outer trim) sends the trigger alone. Anything else is the user's,
    /// outer-trimmed and otherwise verbatim after "Scene: ".
    public static string TrainingPrompt(string? scene)
    {
        var text = (scene ?? "").Trim();
        if (text.Length == 0 || text == BackgroundPrompt || text == OldBackgroundPrompt)
            return Trigger;
        return Trigger + " Scene: " + text;
    }

    public static string UpgradeBackgroundPrompt(string? scene)
    {
        var text = (scene ?? "").Trim();
        return text == OldBackgroundPrompt ? BackgroundPrompt : text;
    }

    /// Original prompt: the prefill IS sent on this route, plus edge completion.
    public static string OriginalPrompt(string? scene)
    {
        var text = UpgradeBackgroundPrompt(scene);
        var prompt = Trigger;
        if (text.Length > 0)
        {
            prompt += " Scene: " + text;
            if (!text.EndsWith('.') && !text.EndsWith('!') && !text.EndsWith('?')) prompt += ".";
        }
        return prompt + " " + EdgeCompletion;
    }

    public static string ForRoute(string route, string? scene) => route switch
    {
        TrainingRoute => TrainingPrompt(scene),
        OriginalRoute => OriginalPrompt(scene),
        _ => throw new ArgumentException($"Unknown prompt route: {route}"),
    };
}

public sealed record Preset(string Key, string Label, string Anchor, Size2 Final, Size2 Standard, Size2 Safe);

public static class Presets
{
    // Beta Standard = the Windows Safe canvases (~1 MP), because mlx-serve
    // conditions Qwen edit references at about 1024x1024 area. No 1.75 MP
    // toggle in the 1.0 beta. Beta Safe is about 0.6 MP.
    public static readonly IReadOnlyList<Preset> All = new[]
    {
        new Preset("iphone", "iPhone 1320x2860", "bottom", new(1320,2860), new(672,1472), new(512,1120)),
        new Preset("ipad", "iPad 1320x1760", "bottom", new(1320,1760), new(864,1152), new(672,896)),
        new Preset("ultrawide", "Ultrawide 3754x1056", "center", new(3754,1056), new(1920,544), new(1472,416)),
        new Preset("mac", "Mac 3024x1964", "center", new(3024,1964), new(1248,800), new(992,640)),
        new Preset("3840", "3840x2160", "center", new(3840,2160), new(1312,736), new(1024,576)),
        new Preset("2560", "2560x1440", "center", new(2560,1440), new(1312,736), new(1024,576)),
        new Preset("1920", "1920x1080", "center", new(1920,1080), new(1312,736), new(1024,576)),
        // Shapes: final = native, no sizing-up claim.
        new Preset("square", "Square 1024x1024", "center", new(1024,1024), new(1024,1024), new(768,768)),
        new Preset("landscape", "Landscape 1312x736", "center", new(1312,736), new(1312,736), new(1024,576)),
        new Preset("portrait", "Portrait 832x1216", "center", new(832,1216), new(832,1216), new(640,928)),
    };

    public static Preset ByKey(string key) =>
        All.FirstOrDefault(p => p.Key == key) ?? throw new ArgumentException($"Unknown output: {key}");

    public static Size2 Canvas(Preset p, string mode) => mode switch
    {
        "standard" => p.Standard,
        "safe" => p.Safe,
        _ => throw new ArgumentException($"Unknown resolution mode: {mode}"),
    };

    /// For shapes in Safe mode the final file is the Safe canvas itself
    /// (final = native). Fixed device presets always size up to the device file.
    public static Size2 FinalSize(Preset p, string mode, bool exact7680 = false)
    {
        if (exact7680 && p.Key == "ultrawide") return new Size2(7680, 2160);
        if (p.Key is "square" or "landscape" or "portrait") return Canvas(p, mode);
        return p.Final;
    }
}

public sealed record StagePlan(
    int Index, Placement KnownRect, Placement Rect, Size2 CanvasSize,
    Placement KnownPlacement, Placement OriginalPlacement,
    double KeptFraction, double RectKeptFraction,
    int ExtLeft, int ExtRight, int ExtTop, int ExtBottom);

public sealed record OutpaintPlan(
    Size2 Frame, Placement Placement, double KeptFraction, IReadOnlyList<StagePlan> Stages);

public static class Geometry
{
    public const double MinKeptFraction = 0.45;
    public const double MaxSideExtension = 1.0;
    public const int QwenMaxSide = 2048;
    public const int KleinMaxSide = 1536;
    public const long ReferenceCapPixels = 1024L * 1024;

    // Python round() is half-to-even; Math.Round defaults to ToEven. Keep it.
    public static int Round(double v) => (int)Math.Round(v, MidpointRounding.ToEven);

    public static Placement FitWholePhoto(Size2 source, Size2 frame, string anchor)
    {
        if (source.W <= 0 || source.H <= 0 || frame.W <= 0 || frame.H <= 0)
            throw new ArgumentException("Image and frame dimensions must be positive.");
        var scale = Math.Min((double)frame.W / source.W, (double)frame.H / source.H);
        var width = Math.Max(1, Math.Min(frame.W, Round(source.W * scale)));
        var height = Math.Max(1, Math.Min(frame.H, Round(source.H * scale)));
        var x = (frame.W - width) / 2;
        var y = anchor switch
        {
            "bottom" => frame.H - height,
            "top" => 0,
            "center" => (frame.H - height) / 2,
            _ => throw new ArgumentException($"Unknown anchor: {anchor}"),
        };
        return new Placement(x, y, width, height);
    }

    /// The anti-seam rule: a rectangle in another size is the generation
    /// rectangle scaled edge-for-edge, generated edges rounded outward,
    /// frame-touching edges exact. Never a fresh fit.
    public static Placement AlignedPlacement(Placement p, Size2 from, Size2 to)
    {
        double sx = (double)to.W / from.W, sy = (double)to.H / from.H;
        const double eps = 1e-9;
        var x = p.X <= 0 ? 0 : (int)Math.Floor(p.X * sx + eps);
        var y = p.Y <= 0 ? 0 : (int)Math.Floor(p.Y * sy + eps);
        var right = p.Right >= from.W ? to.W : (int)Math.Ceiling(p.Right * sx - eps);
        var bottom = p.Bottom >= from.H ? to.H : (int)Math.Ceiling(p.Bottom * sy - eps);
        x = Math.Clamp(x, 0, to.W - 1); y = Math.Clamp(y, 0, to.H - 1);
        right = Math.Clamp(right, x + 1, to.W); bottom = Math.Clamp(bottom, y + 1, to.H);
        return new Placement(x, y, right - x, bottom - y);
    }

    public static Placement RectPlacement(Placement rect, Placement stageRect, Size2 canvas)
    {
        var rel = new Placement(rect.X - stageRect.X, rect.Y - stageRect.Y, rect.Width, rect.Height);
        return AlignedPlacement(rel, stageRect.Size, canvas);
    }

    public static List<Placement> StageRects(Placement p, Size2 frame, int count)
    {
        var rects = new List<Placement> { p };
        int left = p.X, right = frame.W - p.Right, top = p.Y, bottom = frame.H - p.Bottom;
        for (var index = 1; index < count; index++)
        {
            var fraction = (double)index / count;
            int Dim(int known, int full) => known >= full ? full
                : Math.Max(known, Math.Min(full, Round(known * Math.Pow((double)full / known, fraction))));
            int width = Dim(p.Width, frame.W), height = Dim(p.Height, frame.H);
            var x = left + right <= 0 ? p.X : Round(p.X - (width - p.Width) * (double)left / (left + right));
            var y = top + bottom <= 0 ? p.Y : Round(p.Y - (height - p.Height) * (double)top / (top + bottom));
            x = Math.Max(0, Math.Min(x, Math.Min(p.X, frame.W - width)));
            y = Math.Max(0, Math.Min(y, Math.Min(p.Y, frame.H - height)));
            if (x + width < p.Right) x = p.Right - width;
            if (y + height < p.Bottom) y = p.Bottom - height;
            rects.Add(new Placement(x, y, width, height));
        }
        rects.Add(new Placement(0, 0, frame.W, frame.H));
        return rects;
    }

    public static (int L, int R, int T, int B) Extensions(Placement known, Placement target) =>
        (known.X - target.X, target.Right - known.Right, known.Y - target.Y, target.Bottom - known.Bottom);

    public static int StageCount(Placement p, Size2 frame)
    {
        var kept = (double)p.Area / frame.Area;
        if (kept >= 1.0) return 1;
        for (var count = 1; count <= 64; count++)
        {
            if (Math.Pow(kept, 1.0 / count) < MinKeptFraction - 1e-12) continue;
            var rects = StageRects(p, frame, count);
            var ok = true;
            for (var i = 1; i < rects.Count; i++)
            {
                var known = rects[i - 1];
                var e = Extensions(known, rects[i]);
                if (Math.Max(e.L, e.R) > known.Width * MaxSideExtension ||
                    Math.Max(e.T, e.B) > known.Height * MaxSideExtension) { ok = false; break; }
            }
            if (ok) return count;
        }
        throw new InvalidOperationException("No Qwen stage plan fits this photo and frame");
    }

    /// Intermediate stage size: the rectangle's aspect at the target
    /// megapixels on the 32 px grid, capped for mlx-serve (area at most
    /// 1024x1024, sides at most 2048; relax the +-6% band, never the cap).
    public static Size2 IntermediateSize(Size2 rect, long targetPixels, bool capped = true)
    {
        if (capped) targetPixels = Math.Min(targetPixels, ReferenceCapPixels);
        var aspect = (double)rect.W / rect.H;
        var idealW = Math.Sqrt(targetPixels * aspect);
        var idealH = targetPixels / idealW;
        (double, long, int, int)? bestInBand = null, bestAny = null;
        Size2 sizeInBand = default, sizeAny = default;
        for (var w = Math.Max(32, (Round(idealW / 32) - 8) * 32); w <= (Round(idealW / 32) + 8) * 32; w += 32)
        for (var h = Math.Max(32, (Round(idealH / 32) - 8) * 32); h <= (Round(idealH / 32) + 8) * 32; h += 32)
        {
            if (capped && ((long)w * h > ReferenceCapPixels || w > QwenMaxSide || h > QwenMaxSide)) continue;
            var score = (Math.Abs(Math.Log((double)w / h / aspect)) + 0.2 * Math.Abs(Math.Log((double)w * h / targetPixels)),
                         Math.Abs((long)w * h - targetPixels), w, h);
            if (bestAny is null || score.CompareTo(bestAny.Value) < 0) { bestAny = score; sizeAny = new(w, h); }
            if (Math.Abs((double)w * h / targetPixels - 1) <= 0.06 &&
                (bestInBand is null || score.CompareTo(bestInBand.Value) < 0)) { bestInBand = score; sizeInBand = new(w, h); }
        }
        if (bestInBand is not null) return sizeInBand;
        if (bestAny is not null) return sizeAny;
        throw new InvalidOperationException("No intermediate canvas fits the engine caps");
    }

    public static OutpaintPlan Plan(Size2 source, Size2 frame, string anchor, int? stagesOverride = null)
    {
        if (stagesOverride is 0) throw new ArgumentException("Stage count must be at least 1.");
        var placement = FitWholePhoto(source, frame, anchor);
        var count = stagesOverride ?? StageCount(placement, frame);
        var rects = StageRects(placement, frame, count);
        var target = Math.Min(frame.Area, ReferenceCapPixels);
        var stages = new List<StagePlan>();
        for (var i = 1; i < rects.Count; i++)
        {
            var known = rects[i - 1]; var rect = rects[i];
            var canvas = i == rects.Count - 1 ? frame : IntermediateSize(rect.Size, target);
            var knownPlacement = RectPlacement(known, rect, canvas);
            var originalPlacement = RectPlacement(placement, rect, canvas);
            var e = Extensions(known, rect);
            stages.Add(new StagePlan(i - 1, known, rect, canvas, knownPlacement, originalPlacement,
                (double)knownPlacement.Area / canvas.Area, (double)known.Area / rect.Area,
                e.L, e.R, e.T, e.B));
        }
        return new OutpaintPlan(frame, placement, (double)placement.Area / frame.Area, stages);
    }

    /// mlx-serve silently clamps/floors sizes, so PanGen validates first.
    public static void ValidateQwenEditCanvas(Size2 s)
    {
        if (s.W % 32 != 0 || s.H % 32 != 0 || s.W < 32 || s.H < 32 || s.W > QwenMaxSide || s.H > QwenMaxSide)
            throw new InvalidOperationException(
                $"Internal error: Qwen canvas {s} is outside the engine's edit limits (multiples of 32, at most {QwenMaxSide} a side). Nothing was sent.");
    }

    public static void ValidateKleinCanvas(Size2 s)
    {
        if (s.W % 32 != 0 || s.H % 32 != 0 || s.W < 256 || s.H < 256 || s.W > KleinMaxSide || s.H > KleinMaxSide)
            throw new InvalidOperationException(
                $"Internal error: Klein canvas {s} is outside the engine's limits (multiples of 32, 256 to {KleinMaxSide} a side). Nothing was sent.");
    }

    /// Klein edit size: photo aspect, at most ~1 MP and 1536 a side, 32 grid.
    /// The engine's own reference handling can still shave a tiny /32 cover
    /// crop in conditioning; PanGen itself never crops the photo it sends.
    public static Size2 KleinEditSize(Size2 source)
    {
        var target = Math.Min(source.Area, ReferenceCapPixels);
        var s = IntermediateSize(source, target);
        int Clamp32(int v) => Math.Clamp(v, 256, KleinMaxSide) / 32 * 32;
        var result = new Size2(Math.Max(256, Clamp32(s.W)), Math.Max(256, Clamp32(s.H)));
        ValidateKleinCanvas(result);
        return result;
    }

    /// Qwen edit size (Best Quality edit, no LoRA): photo aspect, at most
    /// ~1 MP (mlx-serve conditions Qwen references at about 1024) and
    /// 1536 a side, on the 32 px grid. An extreme aspect that would pass
    /// 1536 on the long side is scaled down proportionally, never clamped
    /// into a different aspect.
    public static Size2 QwenEditSize(Size2 source)
    {
        // Direct scale (not IntermediateSize, whose search window around a
        // 1 MP ideal misses the caps entirely at extreme aspects).
        var scale = Math.Min(1.0, Math.Min(
            Math.Sqrt((double)ReferenceCapPixels / source.Area),
            (double)KleinMaxSide / Math.Max(source.W, source.H)));
        int Grid(int v) => Math.Clamp(Geometry.Round(v * scale / 32.0) * 32, 32, KleinMaxSide);
        int w = Grid(source.W), h = Grid(source.H);
        while ((long)w * h > ReferenceCapPixels)
            if (w >= h && w > 32) w -= 32; else if (h > 32) h -= 32; else break;
        var result = new Size2(w, h);
        ValidateQwenEditCanvas(result);
        return result;
    }

    public static int BoundaryRepairPx(Size2 from, Size2 to) =>
        Math.Clamp((int)Math.Ceiling(3.5 * Math.Max((double)to.W / from.W, (double)to.H / from.H)), 4, 16);
}

public static class Seeds
{
    public const long SeedMax = (1L << 31) - 1;
    public const string Refusal = "Seed must be a whole number from 0 to 2147483647, or blank for random.";

    public static long Parse(string? text, Random? rng = null)
    {
        var t = (text ?? "").Trim();
        if (t.Length == 0) return (rng ?? Random.Shared).NextInt64(0, SeedMax + 1);
        if (!long.TryParse(t, NumberStyles.None, CultureInfo.InvariantCulture, out var v) || v < 0 || v > SeedMax)
            throw new ArgumentException(Refusal);
        return v;
    }

    public static long Offset(long seed, long n) => ((seed + n) % (SeedMax + 1) + SeedMax + 1) % (SeedMax + 1);
}

public static class Naming
{
    public static string SanitisedStem(string pathOrName)
    {
        var name = Path.GetFileNameWithoutExtension(pathOrName ?? "");
        var sb = new StringBuilder();
        var lastHyphen = true; // also trims leading hyphens
        foreach (var c in name)
        {
            if (char.IsLetterOrDigit(c)) { sb.Append(c); lastHyphen = false; }
            else if (!lastHyphen) { sb.Append('-'); lastHyphen = true; }
        }
        var s = sb.ToString().Trim('-');
        if (s.Length > 48) s = s[..48].Trim('-');
        return s.Length == 0 ? "image" : s;
    }

    public static string BaseName(string stem, string tokens, DateTime when, long seed) =>
        $"mac-{stem}-{tokens}-{when:yyyyMMdd-HHmmss}-seed{seed}";

    /// First unused name: PNG, sidecar and History must all be free, plus
    /// anything reserved earlier in this process (same-second collisions).
    public static string Unique(string folder, string baseName, ISet<string> reserved, Func<string, bool> knownToHistory)
    {
        for (var n = 1; ; n++)
        {
            var candidate = n == 1 ? baseName : $"{baseName}-{n}";
            if (reserved.Contains(candidate) || knownToHistory(candidate + ".png")) continue;
            if (File.Exists(Path.Combine(folder, candidate + ".png")) ||
                File.Exists(Path.Combine(folder, candidate + ".png.json"))) continue;
            reserved.Add(candidate);
            return candidate;
        }
    }
}

/// Real progress only, and terminal is terminal: once done/error/cancelled/
/// stopped, late updates can never resurrect or repaint the job.
public sealed class ProgressTracker
{
    public enum State { Running, Done, Error, Cancelled, Stopped }

    private readonly DateTimeOffset _started;
    private readonly Func<DateTimeOffset> _now;
    private DateTimeOffset? _ended;
    private readonly List<double> _stepIntervals = new();
    private DateTimeOffset? _lastStepAt;
    private int _lastStep;
    private readonly List<double> _passSeconds = new();
    private DateTimeOffset _passStarted;

    public ProgressTracker(int totalPasses, Func<DateTimeOffset>? now = null)
    {
        TotalPasses = Math.Max(1, totalPasses);
        _now = now ?? (() => DateTimeOffset.Now);
        _started = _now();
        _passStarted = _started;
    }

    public int TotalPasses { get; private set; }
    public int CompletedPasses { get; private set; }
    public State Status { get; private set; } = State.Running;
    public string Phase { get; private set; } = "Starting";
    public string? ErrorMessage { get; private set; }
    public int? Step { get; private set; }
    public int? StepTotal { get; private set; }
    public bool HasStepFeed { get; private set; }
    private double _frozenPercent;

    public bool Terminal => Status != State.Running;
    public bool Indeterminate => !Terminal && Percent is null;
    public TimeSpan Elapsed => (_ended ?? _now()) - _started;

    public double? Percent
    {
        get
        {
            if (Status == State.Done) return 100.0;
            if (Terminal) return _frozenPercent;
            var fraction = 0.0;
            if (HasStepFeed && Step is { } s && StepTotal is { } t && t > 0)
                fraction = Math.Clamp((double)s / t, 0, 1);
            return Math.Min(100.0, 100.0 * (CompletedPasses + fraction) / TotalPasses);
        }
    }

    public string Headline => Status switch
    {
        State.Done => "Finished",
        State.Error => "Failed",
        State.Cancelled => "Cancelled",
        State.Stopped => "Stopped",
        _ => Phase,
    };

    public void SetPhase(string phase)
    {
        if (Terminal) return;
        Phase = phase;
    }

    public void ReportStep(string stage, int step, int total)
    {
        if (Terminal) return;
        Phase = stage;
        if (total <= 0) return;
        var now = _now();
        if (step > 0 && _lastStepAt is { } last && step > _lastStep)
            _stepIntervals.Add((now - last).TotalSeconds / (step - _lastStep));
        if (step > 0) { _lastStepAt = now; _lastStep = step; }
        Step = step; StepTotal = total; HasStepFeed = true;
    }

    public void PassCompleted()
    {
        if (Terminal) return;
        _passSeconds.Add((_now() - _passStarted).TotalSeconds);
        _passStarted = _now();
        CompletedPasses = Math.Min(TotalPasses, CompletedPasses + 1);
        Step = null; StepTotal = null; HasStepFeed = false;
        _lastStepAt = null; _lastStep = 0; _stepIntervals.Clear();
    }

    /// Grow the denominator when extra real passes join the job (the
    /// silent repetition-QC retry). Progress stays honest; the reason
    /// is never surfaced.
    public void AddPasses(int extra)
    {
        if (Terminal || extra <= 0) return;
        TotalPasses += extra;
    }

    /// ETA only from measured step intervals (at least 2) or finished-pass
    /// averages. Null means "not known yet", never an invented number.
    public TimeSpan? Eta
    {
        get
        {
            if (Status == State.Done) return TimeSpan.Zero;
            if (Terminal) return null;
            if (_stepIntervals.Count >= 2 && Step is { } s && StepTotal is { } t && t > s)
            {
                var perStep = _stepIntervals.Average();
                var rest = perStep * (t - s);
                var passesLeft = TotalPasses - CompletedPasses - 1;
                if (passesLeft > 0)
                    rest += passesLeft * (_passSeconds.Count > 0 ? _passSeconds.Average() : perStep * t);
                return TimeSpan.FromSeconds(rest);
            }
            if (_passSeconds.Count > 0 && CompletedPasses < TotalPasses)
                return TimeSpan.FromSeconds(_passSeconds.Average() * (TotalPasses - CompletedPasses));
            return null;
        }
    }

    private void End(State state, string? message)
    {
        if (Terminal) return;
        _frozenPercent = Percent ?? 0;
        Status = state;
        ErrorMessage = message;
        _ended = _now();
    }

    public void Done(string? phase = null) { if (phase != null && !Terminal) Phase = phase; End(State.Done, null); }
    public void Fail(string message) => End(State.Error, message);
    public void Cancel(string? message = null) => End(State.Cancelled, message);
    public void Stop(string message) => End(State.Stopped, message);
}
