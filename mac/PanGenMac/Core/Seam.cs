namespace PanGenMac.Core;

/// The v4 seam composite, ported from the Windows logic per CORE-SPEC §3.
/// Qwen redraws the whole frame, so its copy of the photo sits at a slightly
/// different brightness, contrast, colour, sharpness and grain; a hard paste
/// draws the rectangle. The fix moves the generated side, never the photo:
/// global edge-band tone fit (with refusal), local blurred gain map, boundary
/// correction on both sides, boundary-line repair that never erases a
/// continuation, subject-protected feather, measured texture match, then the
/// whole uncropped photo back through the mask.
///
/// Known port differences, stated plainly: Gaussian blur is a three-box
/// approximation by sigma (not byte-exact Pillow), and grain is deterministic
/// from the job seed (Windows grain is unseeded). Geometry and LUT arithmetic
/// are exact.
public static class Seam
{
    public const int ToneBandPx = 80, CorrectionPx = 80, QwenCorrectionPx = 300;
    public const double ToneGainLo = 0.85, ToneGainHi = 1.18, ToneOffset = 32.0;
    public const double ToneMaxMove = 40.0, CorrectionMax = 40.0;
    public const double CorrectionFull = 36.0, CorrectionNone = 80.0;
    public const double RepairSame = 40.0, RepairDifferent = 90.0, LineMax = 48.0;
    public const int SubjectTransitionPx = 10, FeatherPx = 84, GainSigma = 30;
    public const double GainCapLo = 0.78, GainCapHi = 1.28;
    public const double ProtectLo = 22.0, ProtectHi = 48.0;

    public enum Edge { Left, Right, Top, Bottom }

    private static int Round(double v) => Geometry.Round(v);

    public static List<Edge> GeneratedEdges(RgbImage frame, Placement p)
    {
        var edges = new List<Edge>();
        if (p.X > 0) edges.Add(Edge.Left);
        if (p.Right < frame.W) edges.Add(Edge.Right);
        if (p.Y > 0) edges.Add(Edge.Top);
        if (p.Bottom < frame.H) edges.Add(Edge.Bottom);
        return edges;
    }

    // Edge coordinates: i runs along the photo's span on that edge; d >= 0 is
    // generated pixels outside the rectangle (0 = first outside), d < 0 is
    // inside (-1 = the photo's edge pixel).
    private static (int X, int Y) FrameXY(Placement p, Edge e, int i, int d) => e switch
    {
        Edge.Left => (p.X - 1 - d, p.Y + i),
        Edge.Right => (p.Right + d, p.Y + i),
        Edge.Top => (p.X + i, p.Y - 1 - d),
        _ => (p.X + i, p.Bottom + d),
    };

    private static (int X, int Y) PhotoXY(Placement p, Edge e, int i, int d) => e switch
    {
        Edge.Left => (-1 - d, i),
        Edge.Right => (p.Width + d, i),
        Edge.Top => (i, -1 - d),
        _ => (i, p.Height + d),
    };

    private static int Span(Placement p, Edge e) => e is Edge.Left or Edge.Right ? p.Height : p.Width;
    private static int Across(Placement p, Edge e) => e is Edge.Left or Edge.Right ? p.Width : p.Height;
    private static int Available(RgbImage f, Placement p, Edge e) => e switch
    {
        Edge.Left => p.X, Edge.Right => f.W - p.Right, Edge.Top => p.Y, _ => f.H - p.Bottom,
    };

    private static double Median(IEnumerable<double> values)
    {
        var a = values.OrderBy(v => v).ToArray();
        if (a.Length == 0) return 0;
        return a.Length % 2 == 1 ? a[a.Length / 2] : (a[a.Length / 2 - 1] + a[a.Length / 2]) / 2;
    }

    // ---------- Step 1: global edge-band tone fit, and refusal ----------

    public sealed record ToneResult(bool Applied, int Samples, int Corresponding,
        (double Gain, double Offset)[] Channels, string? Refusal);

    public static ToneResult ToneFit(RgbImage frame, RgbImage photo, Placement p, List<Edge> edges, double scale)
    {
        var inset = Round(8 * scale);
        var depth = Round(ToneBandPx * scale);
        var cell = Math.Max(4, Round(10 * scale));
        var pairs = new List<(int[] Redrawn, int[] Real)>();
        foreach (var e in edges)
        {
            var across = Across(p, e);
            var start = Math.Min(inset, Math.Max(0, (across - 1) / 4));
            var bandDepth = Math.Max(1, Math.Min(depth, across - start));
            // Band rectangle in photo coordinates.
            Placement band = e switch
            {
                Edge.Left => new(start, 0, bandDepth, p.Height),
                Edge.Right => new(p.Width - start - bandDepth, 0, bandDepth, p.Height),
                Edge.Top => new(0, start, p.Width, bandDepth),
                _ => new(0, p.Height - start - bandDepth, p.Width, bandDepth),
            };
            var real = photo.Crop(band).GaussianBlur(5 * scale);
            var redrawn = frame.Crop(new Placement(band.X + p.X, band.Y + p.Y, band.Width, band.Height)).GaussianBlur(5 * scale);
            int cw = Math.Max(1, Round((double)band.Width / cell)), ch = Math.Max(1, Round((double)band.Height / cell));
            real = real.ResizeBox(cw, ch); redrawn = redrawn.ResizeBox(cw, ch);
            for (var i = 0; i < cw * ch; i++)
                pairs.Add((new[] { (int)redrawn.Px[i * 3], redrawn.Px[i * 3 + 1], redrawn.Px[i * 3 + 2] },
                           new[] { (int)real.Px[i * 3], real.Px[i * 3 + 1], real.Px[i * 3 + 2] }));
        }
        var kept = pairs.Where(q => Enumerable.Range(0, 3).Max(c => Math.Abs(q.Redrawn[c] - q.Real[c])) <= 64).ToList();
        var identity = new[] { (1.0, 0.0), (1.0, 0.0), (1.0, 0.0) };
        if (kept.Count < 40 || kept.Count < 0.35 * pairs.Count)
            return new ToneResult(false, pairs.Count, kept.Count, identity,
                "the redraw does not correspond to the photo at the edges, so no tone fit, gain map or feather was trusted");

        var channels = new (double, double)[3];
        for (var c = 0; c < 3; c++)
        {
            var xs = kept.Select(q => (double)q.Redrawn[c]).ToArray();
            var ys = kept.Select(q => (double)q.Real[c]).ToArray();
            var ordered = xs.OrderBy(v => v).ToArray();
            var n = xs.Length;
            var spread = ordered[Math.Min(n - 1, 9 * n / 10)] - ordered[n / 10];
            double gain, offset;
            if (spread < 32)
            {
                gain = 1.0;
                offset = Median(ys.Zip(xs, (y, x) => y - x));
            }
            else
            {
                var weights = Enumerable.Repeat(1.0, n).ToArray();
                gain = 1.0; offset = 0.0;
                for (var round = 0; round < 8; round++)
                {
                    var sw = weights.Sum();
                    if (sw < 20 && round > 0) break;
                    var mx = xs.Zip(weights, (x, w) => x * w).Sum() / sw;
                    var my = ys.Zip(weights, (y, w) => y * w).Sum() / sw;
                    var variance = xs.Zip(weights, (x, w) => w * (x - mx) * (x - mx)).Sum();
                    if (variance <= 0) break;
                    var covariance = Enumerable.Range(0, n).Sum(i => weights[i] * (xs[i] - mx) * (ys[i] - my));
                    gain = Math.Clamp(covariance / variance, ToneGainLo, ToneGainHi);
                    offset = my - gain * mx;
                    var residuals = Enumerable.Range(0, n).Select(i => ys[i] - (gain * xs[i] + offset)).ToArray();
                    var mad = Median(residuals.Select(Math.Abs));
                    var limit = Math.Max(10.0, 3.0 * 1.4826 * mad);
                    weights = residuals.Select(r =>
                    {
                        var u = r / limit;
                        return Math.Abs(u) >= 1 ? 0.0 : Math.Pow(1 - u * u, 2); // bisquare
                    }).ToArray();
                    if (weights.Sum() < 20) break;
                }
                var trusted = Enumerable.Range(0, n).Where(i => weights[i] > 0.3).ToArray();
                var use = trusted.Length > 0 ? trusted : Enumerable.Range(0, n).ToArray();
                offset = Median(use.Select(i => ys[i] - gain * xs[i]));
            }
            offset = Math.Clamp(offset, -ToneOffset, ToneOffset);
            var fitError = Median(Enumerable.Range(0, n).Select(i => Math.Abs(ys[i] - (gain * xs[i] + offset))));
            var plainError = Median(Enumerable.Range(0, n).Select(i => Math.Abs(ys[i] - xs[i])));
            channels[c] = fitError > plainError + 0.5 ? (1.0, 0.0) : (gain, offset);
        }
        return new ToneResult(true, pairs.Count, kept.Count, channels, null);
    }

    public static byte ToneLut(double gain, double offset, int v)
    {
        var move = Math.Clamp(gain * v + offset - v, -ToneMaxMove, ToneMaxMove);
        return RgbImage.ClampByte(v + move);
    }

    private static void ApplyTone(RgbImage frame, (double Gain, double Offset)[] channels)
    {
        var luts = channels.Select(ch => Enumerable.Range(0, 256).Select(v => ToneLut(ch.Gain, ch.Offset, v)).ToArray()).ToArray();
        for (long i = 0; i < frame.Px.LongLength; i++) frame.Px[i] = luts[i % 3][frame.Px[i]];
    }

    // ---------- Step 2: local blurred gain map (exact integer arithmetic) ----------

    public static int GainValue(int referenceBlurred, int frameBlurred)
    {
        int lo = Round(GainCapLo * 128), hi = Round(GainCapHi * 128); // 100, 164
        return Math.Clamp((referenceBlurred + 10) * 128 / (frameBlurred + 10), lo, hi);
    }

    public static byte GainApply(int value, int referenceBlurred, int frameBlurred) =>
        (byte)Math.Min(255, value * GainValue(referenceBlurred, frameBlurred) / 128);

    private static void LocalGainMap(RgbImage frame, RgbImage photo, Placement p, double sigma)
    {
        var reference = frame.Clone();
        reference.Paste(photo, p.X, p.Y);
        var frameBlurred = frame.GaussianBlur(sigma);
        var referenceBlurred = reference.GaussianBlur(sigma);
        Parallel.For(0, frame.H, y =>
        {
            for (long i = (long)y * frame.W * 3; i < (long)(y + 1) * frame.W * 3; i++)
                frame.Px[i] = GainApply(frame.Px[i], referenceBlurred.Px[i], frameBlurred.Px[i]);
        });
    }

    // ---------- Step 3: boundary correction ----------

    private static void HarmoniseEdge(RgbImage frame, RgbImage photo, Placement p, Edge e,
        double scale, int decayPx, int repairPx, int insideDepthPx)
    {
        var span = Span(p, e);
        var available = Available(frame, p, e);
        if (available <= 0 || span <= 0) return;
        var depth = Math.Max(3, Round(6 * scale));
        var decay = Math.Max(8, Round(decayPx * scale));
        var skip = available >= repairPx + 2 ? repairPx : 0;
        var outsideDepth = Math.Min(depth, available - skip);
        if (outsideDepth <= 0) return;
        var insideMeasure = Math.Min(depth, Across(p, e));

        var residual = new double[span][];
        var valid = new bool[span];
        for (var i = 0; i < span; i++)
        {
            var real = new double[3]; var gen = new double[3];
            for (var d = 1; d <= insideMeasure; d++)
            {
                var (x, y) = PhotoXY(p, e, i, -d); var px = photo.Get(x, y);
                real[0] += px.R; real[1] += px.G; real[2] += px.B;
            }
            for (var d = 0; d < outsideDepth; d++)
            {
                var (x, y) = FrameXY(p, e, i, skip + d); var px = frame.Get(x, y);
                gen[0] += px.R; gen[1] += px.G; gen[2] += px.B;
            }
            residual[i] = new double[3];
            for (var c = 0; c < 3; c++) residual[i][c] = real[c] / insideMeasure - gen[c] / outsideDepth;
            var (ex, ey) = PhotoXY(p, e, i, -1); var edgePx = photo.Get(ex, ey);
            var (fx, fy) = FrameXY(p, e, i, skip); var framePx = frame.Get(fx, fy);
            var edgeDiff = Math.Max(Math.Abs(edgePx.R - framePx.R),
                           Math.Max(Math.Abs(edgePx.G - framePx.G), Math.Abs(edgePx.B - framePx.B)));
            // Semantic scanlines (a hand, a hem) are masked before smoothing:
            // the subject neither steers the correction nor leaves a smudge.
            valid[i] = edgeDiff < 80 && residual[i].Max(Math.Abs) < 80;
        }
        if (!valid.Any(v => v)) return;

        var radius = Math.Max(4, Round(28 * scale));
        var smoothed = new double[span][];
        for (var i = 0; i < span; i++)
        {
            if (!valid[i]) { smoothed[i] = null!; continue; }
            var sum = new double[3]; var count = 0;
            for (var j = Math.Max(0, i - radius); j <= Math.Min(span - 1, i + radius); j++)
            {
                if (!valid[j]) continue;
                for (var c = 0; c < 3; c++) sum[c] += residual[j][c];
                count++;
            }
            smoothed[i] = sum.Select(s => s / Math.Max(1, count)).ToArray();
        }
        // Linearly interpolate masked gaps between smoothed neighbours.
        var validIdx = Enumerable.Range(0, span).Where(i => valid[i]).ToArray();
        for (var i = 0; i < span; i++)
        {
            if (valid[i]) continue;
            var before = validIdx.LastOrDefault(j => j < i, -1);
            var after = validIdx.FirstOrDefault(j => j > i, -1);
            smoothed[i] = (before, after) switch
            {
                (-1, _) => (double[])smoothed[after].Clone(),
                (_, -1) => (double[])smoothed[before].Clone(),
                _ => Enumerable.Range(0, 3)
                    .Select(c => smoothed[before][c] + (smoothed[after][c] - smoothed[before][c]) * (i - before) / (double)(after - before))
                    .ToArray(),
            };
        }

        for (var i = 0; i < span; i++)
        {
            var worst = smoothed[i].Max(Math.Abs);
            var trust = worst <= CorrectionFull ? 1.0
                : Math.Clamp((CorrectionNone - worst) / (CorrectionNone - CorrectionFull), 0, 1);
            var move = smoothed[i].Select(v => Math.Clamp(v, -CorrectionMax, CorrectionMax) * trust).ToArray();
            if (move.All(v => Math.Abs(v) < 0.01)) continue;
            void Shift(int d, double weight)
            {
                var (x, y) = FrameXY(p, e, i, d);
                if (x < 0 || y < 0 || x >= frame.W || y >= frame.H) return;
                var idx = frame.Idx(x, y);
                for (var c = 0; c < 3; c++) frame.Px[idx + c] = RgbImage.ClampByte(frame.Px[idx + c] + move[c] * weight);
            }
            // Outside: full at the seam, cosine to nothing over decay
            // (weights against decay, only truncated by available).
            for (var d = 0; d < Math.Min(decay, available); d++)
                Shift(d, 0.5 * (1 + Math.Cos(Math.PI * (d + 0.5) / decay)));
            // Inside too (Qwen): full through the overlap, cosine fade over
            // the last stretch. Outside-only manufactures a fresh tone step.
            if (insideDepthPx > 0)
            {
                var inside = Math.Min(insideDepthPx, Across(p, e));
                var fade = Math.Max(8, inside / 3);
                for (var k = 1; k <= inside; k++)
                {
                    var weight = k <= inside - fade ? 1.0
                        : 0.5 * (1 + Math.Cos(Math.PI * (k - (inside - fade) - 0.5) / fade));
                    Shift(-k, Math.Clamp(weight, 0, 1));
                }
            }
        }
    }

    // ---------- Step 4: boundary-line repair ----------

    public static double RepairWeight(double worst)
    {
        if (worst <= RepairSame) return 1.0;
        if (worst >= RepairDifferent) return 0.0;
        var t = (RepairDifferent - worst) / (RepairDifferent - RepairSame);
        return t * t * (3 - 2 * t);
    }

    /// Rebuild a strip from a per-scanline ramp where the sides correspond;
    /// where they do not (anything the crop cut off), keep the model's own
    /// pixels and remove only the measured line offset. Never erase a
    /// continuation.
    private static void RepairStrip(RgbImage frame, Placement p, Edge e, int[] ds,
        Func<int, int[]> cleanInside, Func<int, int[]> cleanOutside, Func<int, double> fraction)
    {
        var span = Span(p, e);
        var weights = new double[span];
        var ramps = new double[span][][];
        var originals = new int[span][][];
        for (var i = 0; i < span; i++)
        {
            var inside = cleanInside(i); var outside = cleanOutside(i);
            weights[i] = RepairWeight(Enumerable.Range(0, 3).Max(c => Math.Abs(outside[c] - inside[c])));
            ramps[i] = new double[ds.Length][]; originals[i] = new int[ds.Length][];
            for (var j = 0; j < ds.Length; j++)
            {
                var f = fraction(ds[j]);
                ramps[i][j] = Enumerable.Range(0, 3).Select(c => inside[c] + (outside[c] - inside[c]) * f).ToArray();
                var (x, y) = FrameXY(p, e, i, ds[j]); var px = frame.Get(x, y);
                originals[i][j] = new[] { px.R, px.G, px.B };
            }
        }
        var offsets = new double[ds.Length][];
        for (var j = 0; j < ds.Length; j++)
        {
            offsets[j] = new double[3];
            var trusted = Enumerable.Range(0, span).Where(i => weights[i] >= 0.8).ToArray();
            for (var c = 0; c < 3; c++)
                offsets[j][c] = trusted.Length < 4 ? 0
                    : Math.Clamp(Median(trusted.Select(i => ramps[i][j][c] - originals[i][j][c])), -LineMax, LineMax);
        }
        for (var i = 0; i < span; i++)
        for (var j = 0; j < ds.Length; j++)
        {
            var (x, y) = FrameXY(p, e, i, ds[j]);
            if (x < 0 || y < 0 || x >= frame.W || y >= frame.H) continue;
            var idx = frame.Idx(x, y);
            for (var c = 0; c < 3; c++)
                frame.Px[idx + c] = RgbImage.ClampByte(
                    weights[i] * ramps[i][j][c] + (1 - weights[i]) * (originals[i][j][c] + offsets[j][c]));
        }
    }

    private static int[] FramePx(RgbImage f, Placement p, Edge e, int i, int d)
    {
        var (x, y) = FrameXY(p, e, i, d); var px = f.Get(x, y);
        return new[] { px.R, px.G, px.B };
    }

    private static void RepairBoundaryAcross(RgbImage frame, Placement p, Edge e, int repairPx)
    {
        var available = Available(frame, p, e);
        var outW = Math.Min(repairPx, available);
        var inW = Math.Min(repairPx, Across(p, e) - 1);
        if (outW <= 0 || inW < 0) return;
        var ds = Enumerable.Range(-inW, inW + outW).ToArray();
        RepairStrip(frame, p, e, ds,
            i => FramePx(frame, p, e, i, -inW - 1),
            i => FramePx(frame, p, e, i, available > outW ? outW : available - 1),
            d => (double)(d + inW + 1) / (inW + outW + 1));
    }

    private static void RepairBoundaryLine(RgbImage frame, RgbImage photo, Placement p, Edge e, int repairPx)
    {
        var available = Available(frame, p, e);
        if (available <= 0) return;
        int[] PhotoEdge(int i)
        {
            var (x, y) = PhotoXY(p, e, i, -1); var px = photo.Get(x, y);
            return new[] { px.R, px.G, px.B };
        }
        if (available == 1) // no clean side: extend the photo edge
        {
            for (var i = 0; i < Span(p, e); i++)
            {
                var (x, y) = FrameXY(p, e, i, 0); var c = PhotoEdge(i);
                frame.Set(x, y, c[0], c[1], c[2]);
            }
            return;
        }
        var strip = Math.Min(repairPx, available - 1);
        RepairStrip(frame, p, e, Enumerable.Range(0, strip).ToArray(),
            PhotoEdge,
            i => FramePx(frame, p, e, i, strip),
            d => (double)(d + 1) / (strip + 1));
    }

    // ---------- Steps 5-6: subject-protected feather, texture, paste ----------

    private static byte[] EdgeDistanceMask(Placement p, List<Edge> edges, int depth)
    {
        var mask = new byte[(long)p.Width * p.Height];
        Array.Fill(mask, (byte)255);
        if (depth <= 0) return mask;
        for (var y = 0; y < p.Height; y++)
        for (var x = 0; x < p.Width; x++)
        {
            var value = 255;
            foreach (var e in edges)
            {
                var d = e switch
                {
                    Edge.Left => x, Edge.Right => p.Width - 1 - x,
                    Edge.Top => y, _ => p.Height - 1 - y,
                };
                var t = Math.Min(1.0, (d + 1.0) / depth);
                value = Math.Min(value, Round(255 * t * t * (3 - 2 * t)));
            }
            mask[y * p.Width + x] = (byte)Math.Clamp(value, 0, 255);
        }
        return mask;
    }

    private static byte[] SeamMask(RgbImage frame, RgbImage photo, Placement p, List<Edge> edges,
        int feather, int transition, double scale)
    {
        var featherMask = EdgeDistanceMask(p, edges, feather);
        var redraw = frame.Crop(p);
        var mismatch = new RgbImage(p.Width, p.Height);
        for (long i = 0; i < (long)p.Width * p.Height; i++)
        {
            var m = 0;
            for (var c = 0; c < 3; c++) m = Math.Max(m, Math.Abs(photo.Px[i * 3 + c] - redraw.Px[i * 3 + c]));
            mismatch.Px[i * 3] = mismatch.Px[i * 3 + 1] = mismatch.Px[i * 3 + 2] = (byte)m;
        }
        mismatch = mismatch.GaussianBlur(Math.Max(2.0, 4 * scale));
        for (long i = 0; i < mismatch.Px.LongLength; i++)
        {
            double v = mismatch.Px[i];
            var t = Math.Clamp((v - ProtectLo) / (ProtectHi - ProtectLo), 0, 1);
            mismatch.Px[i] = (byte)Round(255 * t * t * (3 - 2 * t));
        }
        var protection = mismatch.MaxFilter9().GaussianBlur(Math.Max(1.5, 3 * scale));
        var cap = EdgeDistanceMask(p, edges, transition);
        var mask = new byte[featherMask.Length];
        for (long i = 0; i < mask.LongLength; i++)
            mask[i] = Math.Max(featherMask[i], Math.Min(protection.Px[i * 3], cap[i]));
        return mask;
    }

    private static double DetailEnergy(RgbImage img)
    {
        var lum = img.Gray();
        var blurred = lum.GaussianBlur(1.0);
        double sum = 0; long n = 0;
        for (long i = 0; i < lum.Px.LongLength; i += 3) { sum += Math.Abs(lum.Px[i] - blurred.Px[i]); n++; }
        return n == 0 ? 0 : sum / n;
    }

    // ---------- The composite ----------

    public static (RgbImage Image, Dictionary<string, object?> Treatment) CompositePhotoBack(
        RgbImage frameIn, RgbImage photo, Placement p, bool interiorRedrawn = true,
        int? repairPx = null, long grainSeed = 0)
    {
        var frame = frameIn.Clone();
        var scale = Math.Clamp(Math.Min(frame.W, frame.H) / 1080.0, 0.5, 2.5);
        var repair = repairPx ?? Math.Max(3, Round(5 * scale));
        var edges = GeneratedEdges(frame, p);
        var treatment = new Dictionary<string, object?>
        {
            ["generated_edges"] = edges.Select(e => e.ToString().ToLowerInvariant()).ToArray(),
            ["boundary_repair_px"] = repair,
            ["grain"] = "deterministic from the job seed (Mac choice; Windows grain is unseeded)",
            ["blur"] = "three-box Gaussian approximation by sigma, not byte-exact Pillow",
        };
        if (edges.Count == 0)
        {
            frame.Paste(photo, p.X, p.Y);
            treatment["method"] = "photo fills the frame; plain paste";
            treatment["interior_feather_px"] = 0;
            treatment["correction_depth_px"] = 0;
            return (frame, treatment);
        }

        var feather = Math.Max(12, Round(FeatherPx * scale));
        var minSpan = edges.Min(e => Across(p, e));
        feather = Math.Min(feather, Math.Max(8, minSpan / 3));
        var transition = Math.Min(feather, Math.Max(4, Round(SubjectTransitionPx * scale)));

        var tone = interiorRedrawn
            ? ToneFit(frame, photo, p, edges, scale)
            : new ToneResult(false, 0, 0, new[] { (1.0, 0.0), (1.0, 0.0), (1.0, 0.0) }, "interior was not redrawn");
        treatment["tone_match"] = new Dictionary<string, object?>
        {
            ["samples"] = tone.Samples,
            ["corresponding"] = tone.Corresponding,
            ["applied"] = tone.Applied,
            ["refusal"] = tone.Refusal,
            ["channels"] = tone.Channels.Select(c => new Dictionary<string, object?>
                { ["gain"] = Math.Round(c.Gain, 4), ["offset"] = Math.Round(c.Offset, 2) }).ToArray(),
        };

        if (!tone.Applied)
        {
            foreach (var e in edges)
            {
                HarmoniseEdge(frame, photo, p, e, scale, CorrectionPx, repair, 0);
                RepairBoundaryLine(frame, photo, p, e, repair);
            }
            frame.Paste(photo, p.X, p.Y); // whole and pixel-exact
            treatment["method"] = "refused tone fit: generated-side correction, line repair, hard paste";
            treatment["interior_feather_px"] = 0;
            treatment["correction_depth_px"] = Math.Max(8, Round(CorrectionPx * scale));
            return (frame, treatment);
        }

        ApplyTone(frame, tone.Channels);
        var gainSigma = Math.Max(8.0, GainSigma * scale);
        LocalGainMap(frame, photo, p, gainSigma);
        var insideDepth = feather + Round(60 * scale);
        foreach (var e in edges) HarmoniseEdge(frame, photo, p, e, scale, QwenCorrectionPx, repair, insideDepth);
        foreach (var e in edges) RepairBoundaryAcross(frame, p, e, repair);

        var mask = SeamMask(frame, photo, p, edges, feather, transition, scale);

        var photoDetail = DetailEnergy(photo);
        var redrawDetail = DetailEnergy(frame.Crop(p));
        var deficit = photoDetail - redrawDetail;
        var unsharpPercent = 0; var grainSigma = 0.0;
        if (deficit > 0.8)
        {
            unsharpPercent = (int)Math.Min(95, 35 + deficit * 15);
            frame = frame.Unsharp(Math.Max(1.2, 2.2 * scale), unsharpPercent, 3);
            grainSigma = Math.Min(5.0, deficit * 1.05);
            frame.AddGrain(grainSigma, grainSeed);
        }

        frame.PasteMasked(photo, p.X, p.Y, mask);
        treatment["method"] = "v4: edge-band tone fit, local gain map, both-sides boundary correction, " +
            "continuation-safe line repair, subject-protected feather, measured texture match";
        treatment["interior_feather_px"] = feather;
        treatment["correction_depth_px"] = Math.Max(8, Round(QwenCorrectionPx * scale));
        treatment["local_gain"] = new Dictionary<string, object?>
            { ["sigma_px"] = gainSigma, ["gain_cap"] = new[] { GainCapLo, GainCapHi } };
        treatment["texture_match"] = new Dictionary<string, object?>
        {
            ["photo_detail"] = Math.Round(photoDetail, 3),
            ["redraw_detail"] = Math.Round(redrawDetail, 3),
            ["unsharp_percent"] = unsharpPercent,
            ["grain_sigma"] = Math.Round(grainSigma, 3),
        };
        treatment["subject_protection"] = new Dictionary<string, object?>
            { ["mismatch_lo"] = ProtectLo, ["mismatch_hi"] = ProtectHi, ["edge_transition_px"] = transition };
        return (frame, treatment);
    }
}
