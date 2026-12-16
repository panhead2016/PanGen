namespace PanGenMac.Core;

/// 8-bit RGB buffer. All seam work happens here, with Pillow-like semantics
/// where the Windows logic depends on them (proper Lanczos-3 support scaling,
/// area-average box resize, Gaussian blur by sigma, edge clamp).
public sealed class RgbImage
{
    public int W { get; }
    public int H { get; }
    public byte[] Px { get; } // RGB, row-major
    public Size2 Size => new(W, H);

    public RgbImage(int w, int h, byte fill = 0)
    {
        if (w <= 0 || h <= 0) throw new ArgumentException("Image dimensions must be positive.");
        W = w; H = h; Px = new byte[(long)w * h * 3];
        if (fill != 0) Array.Fill(Px, fill);
    }

    public RgbImage(int w, int h, byte[] px)
    {
        if (px.LongLength != (long)w * h * 3) throw new ArgumentException("Pixel buffer size mismatch.");
        W = w; H = h; Px = px;
    }

    public RgbImage Clone() => new(W, H, (byte[])Px.Clone());
    public int Idx(int x, int y) => (y * W + x) * 3;

    public (int R, int G, int B) Get(int x, int y)
    {
        var i = Idx(Math.Clamp(x, 0, W - 1), Math.Clamp(y, 0, H - 1));
        return (Px[i], Px[i + 1], Px[i + 2]);
    }

    public void Set(int x, int y, int r, int g, int b)
    {
        if (x < 0 || y < 0 || x >= W || y >= H) return;
        var i = Idx(x, y);
        Px[i] = ClampByte(r); Px[i + 1] = ClampByte(g); Px[i + 2] = ClampByte(b);
    }

    public static byte ClampByte(double v) => (byte)Math.Clamp(Math.Round(v, MidpointRounding.ToEven), 0, 255);
    public static byte ClampByte(int v) => (byte)Math.Clamp(v, 0, 255);

    public RgbImage Crop(Placement p)
    {
        var outImg = new RgbImage(p.Width, p.Height);
        for (var y = 0; y < p.Height; y++)
        {
            var sy = Math.Clamp(p.Y + y, 0, H - 1);
            for (var x = 0; x < p.Width; x++)
            {
                var sx = Math.Clamp(p.X + x, 0, W - 1);
                Array.Copy(Px, Idx(sx, sy), outImg.Px, outImg.Idx(x, y), 3);
            }
        }
        return outImg;
    }

    public void Paste(RgbImage src, int dx, int dy)
    {
        for (var y = 0; y < src.H; y++)
        {
            var ty = dy + y;
            if (ty < 0 || ty >= H) continue;
            for (var x = 0; x < src.W; x++)
            {
                var tx = dx + x;
                if (tx < 0 || tx >= W) continue;
                Array.Copy(src.Px, src.Idx(x, y), Px, Idx(tx, ty), 3);
            }
        }
    }

    /// out = photo*a/255 + frame*(1-a/255), rounded.
    public void PasteMasked(RgbImage src, int dx, int dy, byte[] mask)
    {
        for (var y = 0; y < src.H; y++)
        for (var x = 0; x < src.W; x++)
        {
            int tx = dx + x, ty = dy + y;
            if (tx < 0 || ty < 0 || tx >= W || ty >= H) continue;
            var a = mask[y * src.W + x];
            if (a == 0) continue;
            int si = src.Idx(x, y), ti = Idx(tx, ty);
            if (a == 255) { Array.Copy(src.Px, si, Px, ti, 3); continue; }
            for (var c = 0; c < 3; c++)
                Px[ti + c] = ClampByte((src.Px[si + c] * a + Px[ti + c] * (255 - a)) / 255.0);
        }
    }

    public RgbImage Gray()
    {
        var o = new RgbImage(W, H);
        for (long i = 0; i < Px.LongLength; i += 3)
        {
            var l = (byte)((299 * Px[i] + 587 * Px[i + 1] + 114 * Px[i + 2]) / 1000);
            o.Px[i] = o.Px[i + 1] = o.Px[i + 2] = l;
        }
        return o;
    }

    // ---- Lanczos-3, separable, support widened on downsample, edge clamp ----

    private static double Lanczos(double x)
    {
        if (x == 0) return 1;
        if (Math.Abs(x) >= 3) return 0;
        var px = Math.PI * x;
        return 3 * Math.Sin(px) * Math.Sin(px / 3) / (px * px);
    }

    private static (int Start, double[] Weights)[] Coefficients(int inSize, int outSize)
    {
        var scale = (double)inSize / outSize;
        var filterScale = Math.Max(1.0, scale);
        var support = 3.0 * filterScale;
        var result = new (int, double[])[outSize];
        for (var o = 0; o < outSize; o++)
        {
            var centre = (o + 0.5) * scale;
            var start = (int)Math.Max(0, Math.Floor(centre - support + 0.5));
            var end = (int)Math.Min(inSize, Math.Ceiling(centre + support + 0.5));
            var weights = new double[Math.Max(1, end - start)];
            var sum = 0.0;
            for (var i = start; i < end; i++)
            {
                var w = Lanczos((i + 0.5 - centre) / filterScale);
                weights[i - start] = w; sum += w;
            }
            if (sum != 0) for (var i = 0; i < weights.Length; i++) weights[i] /= sum;
            result[o] = (start, weights);
        }
        return result;
    }

    public RgbImage ResizeLanczos(int w, int h)
    {
        if (w == W && h == H) return Clone();
        var tmp = new RgbImage(w, H);
        var cx = Coefficients(W, w);
        Parallel.For(0, H, y =>
        {
            for (var x = 0; x < w; x++)
            {
                var (start, weights) = cx[x];
                double r = 0, g = 0, b = 0;
                for (var i = 0; i < weights.Length; i++)
                {
                    var si = Idx(Math.Min(W - 1, start + i), y);
                    r += Px[si] * weights[i]; g += Px[si + 1] * weights[i]; b += Px[si + 2] * weights[i];
                }
                var ti = tmp.Idx(x, y);
                tmp.Px[ti] = ClampByte(r); tmp.Px[ti + 1] = ClampByte(g); tmp.Px[ti + 2] = ClampByte(b);
            }
        });
        if (h == H) return tmp;
        var outImg = new RgbImage(w, h);
        var cy = Coefficients(H, h);
        Parallel.For(0, h, y =>
        {
            var (start, weights) = cy[y];
            for (var x = 0; x < w; x++)
            {
                double r = 0, g = 0, b = 0;
                for (var i = 0; i < weights.Length; i++)
                {
                    var si = tmp.Idx(x, Math.Min(H - 1, start + i));
                    r += tmp.Px[si] * weights[i]; g += tmp.Px[si + 1] * weights[i]; b += tmp.Px[si + 2] * weights[i];
                }
                var ti = outImg.Idx(x, y);
                outImg.Px[ti] = ClampByte(r); outImg.Px[ti + 1] = ClampByte(g); outImg.Px[ti + 2] = ClampByte(b);
            }
        });
        return outImg;
    }

    public RgbImage ResizeLanczos(Size2 s) => ResizeLanczos(s.W, s.H);

    /// Area-average resize (profiles and tone samples).
    public RgbImage ResizeBox(int w, int h)
    {
        w = Math.Max(1, w); h = Math.Max(1, h);
        if (w == W && h == H) return Clone();
        var o = new RgbImage(w, h);
        for (var y = 0; y < h; y++)
        {
            double y0 = (double)y * H / h, y1 = (double)(y + 1) * H / h;
            for (var x = 0; x < w; x++)
            {
                double x0 = (double)x * W / w, x1 = (double)(x + 1) * W / w;
                double r = 0, g = 0, b = 0, area = 0;
                for (var sy = (int)Math.Floor(y0); sy < Math.Min(H, (int)Math.Ceiling(y1)); sy++)
                {
                    var wy = Math.Min(y1, sy + 1) - Math.Max(y0, sy);
                    if (wy <= 0) continue;
                    for (var sx = (int)Math.Floor(x0); sx < Math.Min(W, (int)Math.Ceiling(x1)); sx++)
                    {
                        var wx = Math.Min(x1, sx + 1) - Math.Max(x0, sx);
                        if (wx <= 0) continue;
                        var weight = wx * wy; var i = Idx(sx, sy);
                        r += Px[i] * weight; g += Px[i + 1] * weight; b += Px[i + 2] * weight; area += weight;
                    }
                }
                if (area <= 0) area = 1;
                var ti = o.Idx(x, y);
                o.Px[ti] = ClampByte(r / area); o.Px[ti + 1] = ClampByte(g / area); o.Px[ti + 2] = ClampByte(b / area);
            }
        }
        return o;
    }

    // ---- Gaussian blur by sigma: three box passes (standard approximation),
    // prefix sums, edge clamp. Byte-exact Pillow parity is not claimed; the
    // seam tests use measured tolerances for anything blurred. ----

    private static int[] BoxRadii(double sigma, int n = 3)
    {
        var wIdeal = Math.Sqrt(12 * sigma * sigma / n + 1);
        var wl = (int)Math.Floor(wIdeal);
        if (wl % 2 == 0) wl--;
        wl = Math.Max(1, wl);
        var wu = wl + 2;
        var m = Math.Round((12 * sigma * sigma - n * wl * wl - 4.0 * n * wl - 3.0 * n) / (-4.0 * wl - 4));
        var radii = new int[n];
        for (var i = 0; i < n; i++) radii[i] = ((i < m ? wl : wu) - 1) / 2;
        return radii;
    }

    private RgbImage BoxBlurAxis(int radius, bool horizontal)
    {
        if (radius <= 0) return Clone();
        var o = new RgbImage(W, H);
        var lines = horizontal ? H : W;
        var length = horizontal ? W : H;
        Parallel.For(0, lines, line =>
        {
            var prefix = new long[(length + 1) * 3];
            for (var i = 0; i < length; i++)
            {
                var si = horizontal ? Idx(i, line) : Idx(line, i);
                for (var c = 0; c < 3; c++) prefix[(i + 1) * 3 + c] = prefix[i * 3 + c] + Px[si + c];
            }
            for (var i = 0; i < length; i++)
            {
                int lo = i - radius, hi = i + radius; // inclusive window, edge-clamped
                var ti = horizontal ? o.Idx(i, line) : o.Idx(line, i);
                var count = hi - lo + 1;
                for (var c = 0; c < 3; c++)
                {
                    long sum = 0;
                    var a = Math.Max(0, lo); var b = Math.Min(length - 1, hi);
                    sum += prefix[(b + 1) * 3 + c] - prefix[a * 3 + c];
                    var first = horizontal ? Px[Idx(0, line) + c] : Px[Idx(line, 0) + c];
                    var last = horizontal ? Px[Idx(W - 1, line) + c] : Px[Idx(line, H - 1) + c];
                    if (lo < 0) sum += (long)-lo * first;
                    if (hi > length - 1) sum += (long)(hi - (length - 1)) * last;
                    o.Px[ti + c] = ClampByte((double)sum / count);
                }
            }
        });
        return o;
    }

    public RgbImage GaussianBlur(double sigma)
    {
        if (sigma <= 0) return Clone();
        var img = this;
        foreach (var r in BoxRadii(sigma))
            img = img.BoxBlurAxis(r, true).BoxBlurAxis(r, false);
        return img == this ? Clone() : img;
    }

    /// 9x9 maximum (mask dilation), per channel.
    public RgbImage MaxFilter9()
    {
        var tmp = new RgbImage(W, H);
        Parallel.For(0, H, y =>
        {
            for (var x = 0; x < W; x++)
            for (var c = 0; c < 3; c++)
            {
                byte m = 0;
                for (var d = -4; d <= 4; d++) m = Math.Max(m, Px[Idx(Math.Clamp(x + d, 0, W - 1), y) + c]);
                tmp.Px[tmp.Idx(x, y) + c] = m;
            }
        });
        var o = new RgbImage(W, H);
        Parallel.For(0, H, y =>
        {
            for (var x = 0; x < W; x++)
            for (var c = 0; c < 3; c++)
            {
                byte m = 0;
                for (var d = -4; d <= 4; d++) m = Math.Max(m, tmp.Px[tmp.Idx(x, Math.Clamp(y + d, 0, H - 1)) + c]);
                o.Px[o.Idx(x, y) + c] = m;
            }
        });
        return o;
    }

    public RgbImage Unsharp(double sigma, int percent, int threshold)
    {
        var blur = GaussianBlur(sigma);
        var o = Clone();
        for (long i = 0; i < Px.LongLength; i++)
        {
            var diff = Px[i] - blur.Px[i];
            if (Math.Abs(diff) > threshold)
                o.Px[i] = ClampByte(Px[i] + percent / 100.0 * diff);
        }
        return o;
    }

    /// Fine monochrome grain, same value to R/G/B. Deterministic from the
    /// job seed (Windows grain is unseeded; deterministic is the Mac choice,
    /// noted in the sidecar treatment).
    public void AddGrain(double sigma, long seed)
    {
        if (sigma <= 0) return;
        var rng = new Random(unchecked((int)(seed * 2654435761L + 97)));
        for (long i = 0; i < Px.LongLength; i += 3)
        {
            // Box-Muller
            var u1 = Math.Max(1e-12, rng.NextDouble());
            var u2 = rng.NextDouble();
            var n = Math.Sqrt(-2 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2) * sigma;
            for (var c = 0; c < 3; c++) Px[i + c] = ClampByte(Px[i + c] + n);
        }
    }
}
