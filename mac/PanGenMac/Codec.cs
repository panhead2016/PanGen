using PanGenMac.Core;
using SkiaSharp;

namespace PanGenMac;

/// Decode/encode via SkiaSharp (already shipped with Avalonia). First frame
/// only, EXIF orientation applied, real transparency composited onto white
/// (never alpha-dropped), PNG out.
public static class Codec
{
    public static readonly string[] Extensions =
        { ".png", ".jpg", ".jpeg", ".webp", ".bmp", ".gif", ".heic", ".heif", ".tif", ".tiff" };

    public static bool LooksLikeImage(string path) =>
        Extensions.Contains(Path.GetExtension(path).ToLowerInvariant());

    public static Size2? TryDimensions(string path)
    {
        try
        {
            using var fs = File.OpenRead(path);
            using var codec = SKCodec.Create(fs);
            if (codec is null) return null;
            var (w, h) = (codec.Info.Width, codec.Info.Height);
            return codec.EncodedOrigin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop
                or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom
                ? new Size2(h, w) : new Size2(w, h);
        }
        catch { return null; }
    }

    public static (RgbImage Image, bool FlattenedTransparency) Decode(string path) =>
        DecodeBytes(File.ReadAllBytes(path), Path.GetFileName(path));

    public static (RgbImage Image, bool FlattenedTransparency) DecodeBytes(byte[] bytes, string name)
    {
        SKCodec? codec;
        try { codec = SKCodec.Create(new MemoryStream(bytes)); }
        catch { codec = null; }
        if (codec is null)
            throw new InvalidOperationException($"{name} could not be read as an image. It was skipped, not changed.");
        using (codec)
        {
            int w = codec.Info.Width, h = codec.Info.Height;
            if (w <= 0 || h <= 0 || (long)w * h > 150_000_000)
                throw new InvalidOperationException($"{name} is {w}x{h}, outside what PanGen will open (150 megapixels).");
            var info = new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Unpremul);
            using var bitmap = new SKBitmap(info);
            var result = codec.GetPixels(info, bitmap.GetPixels());
            if (result is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
                throw new InvalidOperationException($"{name} could not be decoded ({result}). It was skipped, not changed.");
            var raw = bitmap.Bytes; // RGBA
            var img = new RgbImage(w, h);
            var flattened = false;
            for (long i = 0; i < (long)w * h; i++)
            {
                int r = raw[i * 4], g = raw[i * 4 + 1], b = raw[i * 4 + 2], a = raw[i * 4 + 3];
                if (a < 255)
                {
                    flattened = true;
                    r = (r * a + 255 * (255 - a)) / 255;
                    g = (g * a + 255 * (255 - a)) / 255;
                    b = (b * a + 255 * (255 - a)) / 255;
                }
                img.Px[i * 3] = (byte)r; img.Px[i * 3 + 1] = (byte)g; img.Px[i * 3 + 2] = (byte)b;
            }
            return (ApplyOrientation(img, codec.EncodedOrigin), flattened);
        }
    }

    private static RgbImage ApplyOrientation(RgbImage s, SKEncodedOrigin origin)
    {
        if (origin is SKEncodedOrigin.TopLeft or SKEncodedOrigin.Default) return s;
        var swap = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop
            or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        var o = new RgbImage(swap ? s.H : s.W, swap ? s.W : s.H);
        for (var y = 0; y < s.H; y++)
        for (var x = 0; x < s.W; x++)
        {
            var (dx, dy) = origin switch
            {
                SKEncodedOrigin.TopRight => (s.W - 1 - x, y),
                SKEncodedOrigin.BottomRight => (s.W - 1 - x, s.H - 1 - y),
                SKEncodedOrigin.BottomLeft => (x, s.H - 1 - y),
                SKEncodedOrigin.LeftTop => (y, x),
                SKEncodedOrigin.RightTop => (s.H - 1 - y, x),
                SKEncodedOrigin.RightBottom => (s.H - 1 - y, s.W - 1 - x),
                SKEncodedOrigin.LeftBottom => (y, s.W - 1 - x),
                _ => (x, y),
            };
            var p = s.Get(x, y);
            o.Set(dx, dy, p.R, p.G, p.B);
        }
        return o;
    }

    public static byte[] EncodePng(RgbImage img)
    {
        var info = new SKImageInfo(img.W, img.H, SKColorType.Rgba8888, SKAlphaType.Opaque);
        using var bitmap = new SKBitmap(info);
        var raw = new byte[(long)img.W * img.H * 4];
        for (long i = 0; i < (long)img.W * img.H; i++)
        {
            raw[i * 4] = img.Px[i * 3]; raw[i * 4 + 1] = img.Px[i * 3 + 1];
            raw[i * 4 + 2] = img.Px[i * 3 + 2]; raw[i * 4 + 3] = 255;
        }
        System.Runtime.InteropServices.Marshal.Copy(raw, 0, bitmap.GetPixels(), raw.Length);
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100)
            ?? throw new InvalidOperationException("PNG encoding failed.");
        return data.ToArray();
    }
}

public static class Log
{
    private static readonly object Gate = new();
    public static string Path_ => Path.Combine(AppPaths.LogDir, "pangen.log");

    public static void Write(string message)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.LogDir);
            lock (Gate)
                File.AppendAllText(Path_, $"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}] {message}\n");
        }
        catch { /* logging must never take the app down */ }
    }

    public static string Tail(string path, int lines = 40)
    {
        try
        {
            if (!File.Exists(path)) return "(no log file yet)";
            var all = File.ReadAllLines(path);
            return string.Join("\n", all.TakeLast(lines));
        }
        catch (Exception ex) { return $"(log unreadable: {ex.Message})"; }
    }
}
