namespace PanGenMac.Core;

/// Plain-background vertical method (Windows 1.6.4), ported to Mac staging.
///
/// Before generating, measure the strip of the source photo beside every
/// large extension (the same strip measurement Windows runs in
/// _qwen_plain_background). When every large side sits beside a measured-
/// plain background:
///  - on the training route with a blank / untouched-prefill prompt, the
///    prompt sent is the trigger plus one plain Scene sentence describing
///    the finished frame (never added to the user's own words, never on
///    the Original route);
///  - a frame already inside the training kept-fraction range is generated
///    in ONE stage instead of staging, because stage 2 treats stage 1's
///    invented band as real content to repeat.
///
/// Thresholds are the Windows ones, unchanged: a side is large when its
/// depth is >=180px in the native frame, >=0.28 of the photo's own
/// dimension, and its span >=200px. A large side is plain when plain-cell
/// fraction >=0.55, texture energy <=3.0, no repeated bands in its median
/// profile, depth profile range <=36, span step <=6 (left/right sides),
/// and cross-band count <6. All large sides must pass. A measurement
/// failure reads as not plain, never as an error -- the old path is
/// always available.
public sealed record PlainSide(
    string Side, int DepthPx, double SideRatio, double PlainCells, double Texture,
    bool RepeatedBands, double DepthRange, double SpanRange, double SpanStep,
    int CrossBands, bool Plain)
{
    public Dictionary<string, object?> ToSidecar() => new()
    {
        ["depth_px"] = DepthPx,
        ["side_ratio"] = Math.Round(SideRatio, 3),
        ["photo_plain_cells"] = Math.Round(PlainCells, 3),
        ["photo_texture"] = Math.Round(Texture, 2),
        ["photo_repeated_bands"] = RepeatedBands,
        ["photo_depth_range"] = DepthRange,
        ["photo_span_range"] = SpanRange,
        ["photo_span_step"] = SpanStep,
        ["photo_cross_bands"] = CrossBands,
        ["plain"] = Plain,
    };
}

public sealed record PlainReading(
    bool Plain, bool OneStageException, double KeptFraction, int PlannedStages,
    IReadOnlyDictionary<string, PlainSide> Sides, string? Error = null)
{
    public Dictionary<string, object?> ToSidecar()
    {
        var sides = new Dictionary<string, object?>();
        foreach (var (side, reading) in Sides) sides[side] = reading.ToSidecar();
        var d = new Dictionary<string, object?>
        {
            ["plain"] = Plain,
            ["one_stage_exception"] = OneStageException,
            ["kept_fraction"] = Math.Round(KeptFraction, 6),
            ["planned_stages"] = PlannedStages,
            ["sides"] = sides,
        };
        if (Error is not null) d["error"] = Error;
        return d;
    }
}

public static class PlainBackground
{
    /// Exact Windows REPETITION_QC_SCENE.
    public const string Scene =
        "Scene: the subject against a plain, empty, unbroken background " +
        "that fills the whole picture, with soft light and colour " +
        "changing only gradually from edge to edge.";

    public const int MinDepthPx = 180;
    public const double MinDepthFraction = 0.28;
    public const int MinSpanPx = 200;
    public const double PlainCellsMin = 0.55;
    public const double TextureMax = 3.0;
    public const double ProfileRangeMax = 36.0;
    public const double SpanStepMax = 6.0;
    public const int CrossBandsMax = 6; // cross bands must be < this
    public const double OneStageMinKept = 0.45;
    public const double OneStageMaxSide = 1.25;

    /// The prompt actually sent for a wallpaper job. The plain Scene
    /// sentence is added only when the background measured plain AND the
    /// route is training AND the prompt is blank or the untouched prefill
    /// (exactly the cases TrainingPrompt reduces to the trigger alone).
    /// User words are never rewritten; the Original route never gets it.
    public static (string PromptSent, bool SceneAdded) PromptFor(
        string route, string? scene, PlainReading reading)
    {
        if (reading.Plain && route == Prompts.TrainingRoute &&
            Prompts.TrainingPrompt(scene) == Prompts.Trigger)
            return (Prompts.Trigger + " " + Scene, true);
        return (Prompts.ForRoute(route, scene), false);
    }

    /// Measure the source photo strips beside every large extension, using
    /// the placement Geometry.Plan gives for this frame and anchor. The
    /// photo is read at placement size (native frame scale), strip = the
    /// 20% of the photo nearest that side, as on Windows.
    public static PlainReading Measure(RgbImage photo, Size2 frame, string anchor)
    {
        var kept = 0.0;
        var planned = 0;
        try
        {
            var plan = Geometry.Plan(photo.Size, frame, anchor);
            var p = plan.Placement;
            kept = plan.KeptFraction;
            planned = plan.Stages.Count;
            var placed = photo.ResizeLanczos(p.Size);
            int Strip20(int dim) => Math.Max(1, Geometry.Round(dim * 0.20));
            var strips = new (string Side, int Depth, int Dimension, RgbImage Strip)[]
            {
                ("top", p.Y, p.Height,
                    placed.Crop(new Placement(0, 0, p.Width, Strip20(p.Height)))),
                ("bottom", frame.H - p.Bottom, p.Height,
                    placed.Crop(new Placement(0, p.Height - Strip20(p.Height), p.Width, Strip20(p.Height)))),
                ("left", p.X, p.Width,
                    placed.Crop(new Placement(0, 0, Strip20(p.Width), p.Height))),
                ("right", frame.W - p.Right, p.Width,
                    placed.Crop(new Placement(p.Width - Strip20(p.Width), 0, Strip20(p.Width), p.Height))),
            };
            var large = new Dictionary<string, PlainSide>();
            foreach (var (side, depth, dimension, strip) in strips)
            {
                if (depth <= 0) continue;
                var span = side is "top" or "bottom" ? p.Width : p.Height;
                if (!(depth >= MinDepthPx && depth >= MinDepthFraction * dimension && span >= MinSpanPx))
                    continue;
                var oriented = Orient(strip, side);
                var bands = Bands(oriented, farAtStart: side != "left");
                var plainCells = PlainCellFraction(oriented);
                var texture = TextureEnergy(oriented);
                var (depthRange, spanRange, spanStep) = ProfileRanges(oriented);
                // Cross bands: bands across the span (curtain folds seen
                // edge-on), counted in the strongest channel at prominence
                // >=10 -- the Windows _qc_bands reading of the transposed
                // strip, not a simplified counter.
                var cross = Bands(Rotate90(oriented), farAtStart: true);
                var crossBands = cross.Bands.Count(b => b.Prominence >= 10);
                var plain = plainCells >= PlainCellsMin
                    && texture <= TextureMax
                    && !bands.Repeated
                    && depthRange <= ProfileRangeMax
                    && (side is "top" or "bottom" || spanStep <= SpanStepMax)
                    && crossBands < CrossBandsMax;
                large[side] = new PlainSide(side, depth, (double)depth / dimension,
                    plainCells, texture, bands.Repeated, depthRange, spanRange,
                    spanStep, crossBands, plain);
            }
            var isPlain = large.Count > 0 && large.Values.All(s => s.Plain);
            var oneStage = isPlain
                && planned > 1
                && kept >= OneStageMinKept
                && large.Values.All(s => s.SideRatio <= OneStageMaxSide);
            return new PlainReading(isPlain, oneStage, kept, planned, large);
        }
        catch (Exception ex)
        {
            // Measurement failure = not plain, never an error.
            return new PlainReading(false, false, kept, planned,
                new Dictionary<string, PlainSide>(), $"{ex.GetType().Name}: {ex.Message}");
        }
    }

    // ---- orientation (Pillow _qc_oriented: depth as height, span as width) ----

    internal static RgbImage Orient(RgbImage strip, string side) => side switch
    {
        "left" or "right" => Rotate90(strip),
        "bottom" => FlipTopBottom(strip),
        _ => strip,
    };

    /// Pillow ROTATE_90: counter-clockwise.
    internal static RgbImage Rotate90(RgbImage img)
    {
        var o = new RgbImage(img.H, img.W);
        for (var y = 0; y < img.H; y++)
        for (var x = 0; x < img.W; x++)
        {
            var (r, g, b) = img.Get(x, y);
            o.Set(y, img.W - 1 - x, r, g, b);
        }
        return o;
    }

    internal static RgbImage FlipTopBottom(RgbImage img)
    {
        var o = new RgbImage(img.W, img.H);
        for (var y = 0; y < img.H; y++)
            Array.Copy(img.Px, img.Idx(0, img.H - 1 - y), o.Px, o.Idx(0, y), img.W * 3);
        return o;
    }

    // ---- guards, Windows definitions ----

    /// Share of a 12x8 grid carrying no strong edge, measured at a fixed
    /// 192x128 box resize. A cell is plain when under 1% of its neighbour
    /// pairs jump by >=18 in any channel.
    internal static double PlainCellFraction(RgbImage region)
    {
        var small = region.ResizeBox(192, 128);
        var plain = 0;
        for (var cellY = 0; cellY < 8; cellY++)
        for (var cellX = 0; cellX < 12; cellX++)
        {
            int strong = 0, total = 0;
            for (var y = cellY * 16; y < (cellY + 1) * 16; y++)
            for (var x = cellX * 16; x < (cellX + 1) * 16; x++)
            foreach (var (dx, dy) in new[] { (1, 0), (0, 1) })
            {
                if (x + dx >= 192 || y + dy >= 128) continue;
                var here = small.Get(x, y);
                var there = small.Get(x + dx, y + dy);
                total++;
                if (Math.Max(Math.Abs(here.R - there.R),
                        Math.Max(Math.Abs(here.G - there.G), Math.Abs(here.B - there.B))) >= 18)
                    strong++;
            }
            if (total > 0 && (double)strong / total < 0.01) plain++;
        }
        return plain / 96.0;
    }

    /// Windows _texture_energy: mean absolute difference between the
    /// luminance and its Gaussian blur at sigma 1.0. (The Mac blur is the
    /// three-box approximation in Imaging.cs, not Pillow's kernel; the
    /// threshold is the Windows 3.0 regardless.)
    internal static double TextureEnergy(RgbImage image)
    {
        var grey = image.Gray();
        var blurred = grey.GaussianBlur(1.0);
        double sum = 0;
        for (long i = 0; i < grey.Px.LongLength; i += 3)
            sum += Math.Abs(grey.Px[i] - blurred.Px[i]);
        return sum / Math.Max(1, (long)grey.W * grey.H);
    }

    private static double Median(IEnumerable<int> values)
    {
        var ordered = values.OrderBy(v => v).ToArray();
        var middle = ordered.Length / 2;
        return ordered.Length % 2 == 1
            ? ordered[middle]
            : (ordered[middle - 1] + ordered[middle]) / 2.0;
    }

    /// (r, g, b, luminance, r-b, r-g, g-b) medians of a pixel set.
    private static double[] Quad(IEnumerable<(int R, int G, int B)> pixels)
    {
        var list = pixels.ToList();
        double r = Median(list.Select(p => p.R));
        double g = Median(list.Select(p => p.G));
        double b = Median(list.Select(p => p.B));
        return new[] { r, g, b, (r + g + b) / 3.0, r - b, r - g, g - b };
    }

    private static RgbImage BandSmall(RgbImage region) =>
        region.ResizeBox(Math.Min(region.W, 160), Math.Min(region.H, 384));

    /// Colour swing along the strip's depth and across its span, plus the
    /// sharpest smoothed jump across the span (a horizon is a step, not a
    /// swing). Windows _qc_profile_ranges.
    internal static (double DepthRange, double SpanRange, double SpanStep) ProfileRanges(RgbImage oriented)
    {
        var small = BandSmall(oriented);
        var depth = Enumerable.Range(0, small.H)
            .Select(y => Quad(Enumerable.Range(0, small.W).Select(x => small.Get(x, y)))).ToList();
        var span = Enumerable.Range(0, small.W)
            .Select(x => Quad(Enumerable.Range(0, small.H).Select(y => small.Get(x, y)))).ToList();
        double Swing(List<double[]> profiles)
        {
            var worst = 0.0;
            for (var c = 0; c < 4; c++)
                worst = Math.Max(worst, profiles.Max(q => q[c]) - profiles.Min(q => q[c]));
            return Math.Round(worst, 1);
        }
        var step = 0.0;
        for (var c = 0; c < 7; c++)
        {
            var vals = Smoothed(span.Select(q => q[c]).ToList());
            for (var i = 1; i < vals.Count; i++)
                step = Math.Max(step, Math.Abs(vals[i] - vals[i - 1]));
        }
        return (Swing(depth), Swing(span), Math.Round(step, 2));
    }

    private static List<double> Smoothed(IReadOnlyList<double> raw)
    {
        var count = raw.Count;
        var radius = Math.Max(2, Geometry.Round(count / 48.0));
        var prefix = new double[count + 1];
        for (var i = 0; i < count; i++) prefix[i + 1] = prefix[i] + raw[i];
        var result = new List<double>(count);
        for (var i = 0; i < count; i++)
        {
            int lo = Math.Max(0, i - radius), hi = Math.Min(count, i + radius + 1);
            result.Add((prefix[hi] - prefix[lo]) / (hi - lo));
        }
        return result;
    }

    internal sealed record Band(string Kind, double AtFraction, double Prominence, bool Edge = false);
    internal sealed record BandReading(bool Repeated, List<Band> Bands, double Score,
        string Channel = "", double PaneProminence = 0, string? Reason = null,
        List<Band>? EdgeBands = null);

    /// Alternating peaks and troughs, each the extreme of its window
    /// (Windows _qc_extrema).
    private static List<(int Index, string Kind)> Extrema(IReadOnlyList<double> values, int separation)
    {
        var points = new List<(int, string)>();
        for (var i = 0; i < values.Count; i++)
        {
            int lo = Math.Max(0, i - separation), hi = Math.Min(values.Count, i + separation + 1);
            double windowMax = double.MinValue, windowMin = double.MaxValue;
            for (var j = lo; j < hi; j++)
            {
                windowMax = Math.Max(windowMax, values[j]);
                windowMin = Math.Min(windowMin, values[j]);
            }
            string kind;
            if (values[i] == windowMax) kind = "peak";
            else if (values[i] == windowMin) kind = "trough";
            else continue;
            if (points.Count > 0 && points[^1].Item2 == kind)
            {
                if ((kind == "peak" && values[i] > values[points[^1].Item1]) ||
                    (kind == "trough" && values[i] < values[points[^1].Item1]))
                    points[^1] = (i, kind);
                continue;
            }
            points.Add((i, kind));
        }
        if (points.Count > 0 && points[0].Item1 > 0)
            points.Insert(0, (0, points[0].Item2 == "peak" ? "trough" : "peak"));
        if (points.Count > 0 && points[^1].Item1 < values.Count - 1)
            points.Add((values.Count - 1, points[^1].Item2 == "peak" ? "trough" : "peak"));
        return points;
    }

    /// Interior bands of both kinds plus an edge-truncated plateau at the
    /// far edge only (Windows _qc_profile_bands).
    private static (List<Band> Bands, List<Band> EdgeBands) ProfileBands(
        IReadOnlyList<double> values, bool farAtStart)
    {
        var count = values.Count;
        var points = Extrema(values, Math.Max(4, Geometry.Round(count * 0.07)));
        var bands = new List<Band>();
        for (var j = 1; j < points.Count - 1; j++)
        {
            var (i, kind) = points[j];
            double left = values[points[j - 1].Index], right = values[points[j + 1].Index];
            var prominence = kind == "peak"
                ? Math.Min(values[i] - left, values[i] - right)
                : Math.Min(left - values[i], right - values[i]);
            if (prominence > 0)
                bands.Add(new Band(kind, Math.Round((double)i / Math.Max(1, count - 1), 3),
                    Math.Round(prominence, 1)));
        }
        var edgeBands = new List<Band>();
        var interior = points.Skip(1).Take(Math.Max(0, points.Count - 2)).ToList();
        var window = Math.Max(3, Geometry.Round(count * 0.12));
        var edge = farAtStart ? values.Take(window).ToList() : values.Skip(count - window).ToList();
        if (edge.Count > 0 && edge.Max() - edge.Min() <= 3.0) // REPETITION_QC_EDGE_PLATEAU_RANGE
        {
            var endpoint = farAtStart ? values[0] : values[^1];
            var real = interior.Where(pt => bands.Any(b =>
                b.AtFraction == Math.Round((double)pt.Index / Math.Max(1, count - 1), 3) &&
                b.Prominence >= 6.0)).ToList();
            if (real.Count > 0)
            {
                var target = farAtStart ? real[0] : real[^1];
                var swing = Math.Abs(values[target.Index] - endpoint);
                if (swing >= 28.0) // REPETITION_QC_EDGE_SWING
                    edgeBands.Add(new Band(endpoint > values[target.Index] ? "peak" : "trough",
                        farAtStart ? 0.0 : 1.0, Math.Round(swing, 1), Edge: true));
            }
        }
        return (bands, edgeBands);
    }

    private static readonly string[] ChannelNames =
        { "luminance", "red-blue", "red-green", "green-blue" };

    /// Windows _qc_pane_prominence: strongest perpendicular (pane-shadow)
    /// swing per channel, weaker of the far/near depth halves — a fake
    /// pane shadow runs the whole depth, a subject continuing from the
    /// seam occupies only the near half and must not testify.
    private static double[] PaneProminence(RgbImage small)
    {
        var half = Math.Max(1, small.H / 2);
        double[]? weakest = null;
        foreach (var (y0, y1) in new[] { (0, half), (half, small.H) })
        {
            if (y1 <= y0) continue;
            var profile = Enumerable.Range(0, small.W)
                .Select(x => Quad(Enumerable.Range(y0, y1 - y0).Select(y => small.Get(x, y))))
                .ToList();
            var best = new double[4];
            for (var c = 3; c < 7; c++)
            {
                var (bands, _) = ProfileBands(Smoothed(profile.Select(q => q[c]).ToList()), true);
                best[c - 3] = bands.Count == 0 ? 0 : bands.Max(b => b.Prominence);
            }
            weakest = weakest is null ? best
                : weakest.Zip(best, Math.Min).ToArray();
        }
        return (weakest ?? new double[4]).Select(v => Math.Round(v, 1)).ToArray();
    }

    /// The strongest repeated-band reading of one oriented side (Windows
    /// _qc_bands). Repeated = two bands of one kind at prominence >=10,
    /// two swings >=40 of either kind, an edge plateau matching an
    /// interior band >=30, or (corroborate only) one strong band >=30
    /// backed by a perpendicular pane shadow >=30 in the same channel.
    /// One soft band alone, however strong, is not repetition. The plain
    /// measurement calls this with corroborate=false: the subject's own
    /// head is a perpendicular shadow in the photo strip and must never
    /// switch the check off.
    internal static BandReading Bands(RgbImage region, bool farAtStart, bool corroborate = false)
    {
        var small = BandSmall(region);
        var profile = Enumerable.Range(0, small.H)
            .Select(y => Quad(Enumerable.Range(0, small.W).Select(x => small.Get(x, y)))).ToList();
        var pane = corroborate ? PaneProminence(small) : new double[4];
        // channels: luminance, red-blue, red-green, green-blue (Quad 3..6)
        BandReading? best = null;
        for (var c = 3; c < 7; c++)
        {
            var raw = profile.Select(q => q[c]).ToList();
            var (bands, edgeBands) = ProfileBands(Smoothed(raw), farAtStart);
            var qualifying = bands.Where(b => b.Prominence >= 10.0).ToList();
            var strong = bands.Where(b => b.Prominence >= 30.0).ToList();
            var oscillation = bands.Where(b => b.Prominence >= 40.0).ToList();
            var sameKind = new[] { "peak", "trough" }.Any(kind =>
                qualifying.Count(b => b.Kind == kind) >= 2);
            var edgeMatch = edgeBands.Any(edge => bands.Any(b =>
                b.Kind == edge.Kind && b.Prominence >= 30.0));
            var paneMatch = strong.Count > 0 && pane[c - 3] >= 30.0;
            var repeated = sameKind || oscillation.Count >= 2 || edgeMatch || paneMatch;
            var reason = sameKind ? "same-kind bands"
                : oscillation.Count >= 2 ? "strong oscillation"
                : edgeMatch ? "edge band repeated"
                : paneMatch ? "band with pane shadow" : null;
            var score = Math.Round(bands.Sum(b => Math.Max(0.0, b.Prominence - 6.0)), 1);
            var reading = new BandReading(repeated, bands, score,
                ChannelNames[c - 3], pane[c - 3], reason, edgeBands);
            if (best is null || (reading.Repeated, reading.Score).CompareTo((best.Repeated, best.Score)) > 0)
                best = reading;
        }
        return best!;
    }
}
