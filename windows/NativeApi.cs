using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace LocalGenerator;

// The invisible local backend: ComfyUI plus app/wallpaper_app.py, already
// started by the launcher before this window opens.  Plain HTTP JSON to
// 127.0.0.1 -- no browser, no webview, nothing rendered from a page.

public sealed class NativeApiException : Exception
{
    public int Status { get; }
    public NativeApiException(string message, int status = 0) : base(message) => Status = status;
}

public sealed class NativeApi
{
    // Generation jobs are polled, never held open, but a /unified post can
    // carry a big base64 photo and /batch-zip streams a whole batch, so no
    // short blanket timeout.
    private readonly HttpClient _http = new() { Timeout = Timeout.InfiniteTimeSpan };
    private readonly FileLog _log;

    public NativeApi(FileLog log) => _log = log;

    private static string Url(string path) => Logic.AppUrl + path.TrimStart('/');

    private async Task<JsonObject> SendAsync(HttpMethod method, string path, JsonObject? body,
        int timeoutSeconds, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (timeoutSeconds > 0) limit.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
        using var request = new HttpRequestMessage(method, Url(path));
        if (body != null)
            request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        HttpResponseMessage response;
        try { response = await _http.SendAsync(request, limit.Token); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        { throw new NativeApiException($"The local backend did not answer {path} within {timeoutSeconds} seconds."); }
        catch (HttpRequestException e)
        { throw new NativeApiException("Could not reach the local backend at " + Logic.AppUrl + " — " + e.Message); }
        using (response)
        {
            var text = await response.Content.ReadAsStringAsync(limit.Token);
            JsonObject? data = null;
            try { data = JsonNode.Parse(text) as JsonObject; } catch { }
            if (!response.IsSuccessStatusCode)
                throw new NativeApiException(
                    NativeJson.Str(data, "error") ?? NativeJson.Str(data, "message")
                    ?? $"The local backend said HTTP {(int)response.StatusCode} for {path}",
                    (int)response.StatusCode);
            return data ?? new JsonObject();
        }
    }

    public Task<JsonObject> GetAsync(string path, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Get, path, null, 30, ct);
    public Task<JsonObject> PostAsync(string path, JsonObject? body = null, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, path, body ?? new JsonObject(), 120, ct);
    public Task<JsonObject> DeleteAsync(string path, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Delete, path, null, 30, ct);

    /// GET that treats 404 as "not there" (the optional /ui-info).
    public async Task<JsonObject?> GetOptionalAsync(string path)
    {
        try { return await GetAsync(path); }
        catch (NativeApiException e) when (e.Status == 404) { return null; }
        catch (Exception e) { _log.Write($"Optional {path}: {e.Message}"); return null; }
    }

    public async Task<byte[]?> BytesAsync(string path, CancellationToken ct = default)
    {
        // Bounded like the JSON calls: a hung local backend must not
        // leave a thumbnail or a full-size result loading forever.
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(120));
        try
        {
            using var response = await _http.GetAsync(Url(path), limit.Token);
            return response.IsSuccessStatusCode
                ? await response.Content.ReadAsByteArrayAsync(limit.Token) : null;
        }
        catch { return null; }
    }

    public Task<byte[]?> OutputAsync(string file, CancellationToken ct = default) =>
        BytesAsync("/output/" + Uri.EscapeDataString(file), ct);
    public Task<byte[]?> ThumbAsync(string file, CancellationToken ct = default) =>
        BytesAsync("/thumb/" + Uri.EscapeDataString(file), ct);


    /// A WebP source as a bitmap the window can show, decoded by Pillow
    /// in the backend.  Exact oriented size without bounds; a thumbnail
    /// with them, with Size still the original dimensions.  Nothing is
    /// cached on either side, and a corrupt or oversized file comes back
    /// as a plain error instead of a crash.
    public async Task<NativeDisplayImage> DecodeWebPAsync(byte[] bytes,
        int? maxWidth = null, int? maxHeight = null)
    {
        try
        {
            var r = await PostAsync("/decode-webp",
                NativeWebP.DecodeBody(bytes, maxWidth, maxHeight));
            var png = NativeJson.Str(r, "png_base64");
            var bitmap = png == null ? null
                : await Task.Run(() => NativeImages.Decode(Convert.FromBase64String(png)));
            if (bitmap == null)
                return new NativeDisplayImage(null, null,
                    "The backend decoded that WebP, but the picture could not be shown here.");
            (int W, int H)? size = NativeJson.Int(r, "width") is { } w
                && NativeJson.Int(r, "height") is { } h ? (w, h) : null;
            return new NativeDisplayImage(bitmap, size, null);
        }
        catch (Exception e)
        {
            _log.Write("WebP preview decode failed: " + e.Message);
            return new NativeDisplayImage(null, null, e.Message);
        }
    }

    /// POST /batch-zip streamed straight to the file the user picked, so a
    /// 50-image zip never sits in memory.
    public async Task SaveBatchZipAsync(JsonArray files, string destination)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Url("/batch-zip"))
        {
            Content = new StringContent(new JsonObject { ["files"] = files }.ToJsonString(),
                Encoding.UTF8, "application/json"),
        };
        // A whole batch can take a while to zip, but not forever.
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(15));
        using var response = await _http.SendAsync(request,
            HttpCompletionOption.ResponseHeadersRead, limit.Token);
        if (!response.IsSuccessStatusCode)
        {
            var text = await response.Content.ReadAsStringAsync();
            string? error = null;
            try { error = NativeJson.Str(JsonNode.Parse(text) as JsonObject, "error"); } catch { }
            throw new NativeApiException(error ?? $"The local backend said HTTP {(int)response.StatusCode} for /batch-zip",
                (int)response.StatusCode);
        }
        // Temp file beside the destination, replaced only when the
        // whole ZIP arrived: a timeout or a dead backend can never
        // leave a half-written ZIP wearing the finished name, and an
        // older good ZIP there survives a failed re-download.
        string temp = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var stream = await response.Content.ReadAsStreamAsync(limit.Token))
            await using (var file = File.Create(temp))
                await stream.CopyToAsync(file, limit.Token);
            File.Move(temp, destination, overwrite: true);
        }
        catch
        {
            try { File.Delete(temp); } catch { }
            throw;
        }
    }
}

/// One display decode: the bitmap, the source's original oriented size,
/// or the plain reason there is no picture.
public sealed record NativeDisplayImage(Bitmap? Bitmap, (int W, int H)? Size, string? Error);

public static class NativeImages
{
    // GDI+ decodes PNG/JPEG/BMP/GIF/TIFF.  WebP has no GDI+ codec, so a
    // WebP source goes through NativeApi.DecodeWebPAsync (Pillow in the
    // invisible backend) and previews like everything else.
    public static Bitmap? Decode(byte[] bytes)
    {
        try
        {
            using var stream = new MemoryStream(bytes);
            using var image = Image.FromStream(stream);
            var bitmap = new Bitmap(image);
            ApplyExifOrientation(image, bitmap);
            return bitmap;
        }
        catch { return null; }
    }

    public static Bitmap? DecodeFile(string path)
    {
        try { return Decode(File.ReadAllBytes(path)); }
        catch { return null; }
    }

    /// Oriented dimensions without keeping the bitmap.  Python applies
    /// ImageOps.exif_transpose, so a sideways phone photo must report the
    /// transposed size or the route note and the mask would disagree
    /// with the job.
    public static (int W, int H)? Dimensions(byte[] bytes)
    {
        try
        {
            using var stream = new MemoryStream(bytes);
            using var image = Image.FromStream(stream);
            var orientation = Orientation(image);
            return orientation is >= 5 and <= 8
                ? (image.Height, image.Width) : (image.Width, image.Height);
        }
        catch { return null; }
    }

    private static int Orientation(Image image)
    {
        try
        {
            var item = image.GetPropertyItem(0x0112); // EXIF Orientation
            return item?.Value is { Length: >= 2 } v ? v[0] | (v[1] << 8) : 1;
        }
        catch { return 1; }
    }

    private static void ApplyExifOrientation(Image source, Bitmap bitmap)
    {
        var flip = Orientation(source) switch
        {
            2 => RotateFlipType.RotateNoneFlipX,
            3 => RotateFlipType.Rotate180FlipNone,
            4 => RotateFlipType.Rotate180FlipX,
            5 => RotateFlipType.Rotate90FlipX,
            6 => RotateFlipType.Rotate90FlipNone,
            7 => RotateFlipType.Rotate270FlipX,
            8 => RotateFlipType.Rotate270FlipNone,
            _ => RotateFlipType.RotateNoneFlipNone,
        };
        if (flip != RotateFlipType.RotateNoneFlipNone) bitmap.RotateFlip(flip);
    }

    public static Bitmap Scaled(Bitmap source, int maxWidth, int maxHeight)
    {
        var scale = Math.Min(1.0, Math.Min((double)maxWidth / source.Width, (double)maxHeight / source.Height));
        int w = Math.Max(1, (int)Math.Round(source.Width * scale));
        int h = Math.Max(1, (int)Math.Round(source.Height * scale));
        var result = new Bitmap(w, h);
        using var g = Graphics.FromImage(result);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        g.DrawImage(source, 0, 0, w, h);
        return result;
    }

    public static byte[] PngBytes(Bitmap bitmap)
    {
        using var stream = new MemoryStream();
        bitmap.Save(stream, ImageFormat.Png);
        return stream.ToArray();
    }

    /// Does this decoded picture really contain transparency?
    /// Judged on the bitmap that will be shown, once, by the caller
    /// that shows it -- never by the job kind (an upscaled transparent
    /// logo is not a "background" result, panhead2016 2026-12-14) and
    /// never again on every paint.  A format with no alpha and no
    /// palette answers at once; anything else is locked as BGRA and
    /// scanned a row at a time into one reusable buffer, stopping at
    /// the first alpha byte below 255 (NativeAlpha).  Semi-transparent
    /// edges count.  A picture GDI+ will not lock is shown plain
    /// rather than crashing a preview.
    public static bool HasTransparency(Bitmap bitmap)
    {
        try
        {
            var format = bitmap.PixelFormat;
            if (!Image.IsAlphaPixelFormat(format)
                && format is not (PixelFormat.Format1bppIndexed
                    or PixelFormat.Format4bppIndexed or PixelFormat.Format8bppIndexed))
                return false;
            var data = bitmap.LockBits(new Rectangle(0, 0, bitmap.Width, bitmap.Height),
                ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                var row = new byte[Math.Abs(data.Stride)];
                for (int y = 0; y < bitmap.Height; y++)
                {
                    // Stride carries the direction: a bottom-up bitmap
                    // walks backwards from Scan0, row by row.
                    Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), row, 0, row.Length);
                    if (NativeAlpha.BgraRowHasTransparency(row, bitmap.Width)) return true;
                }
                return false;
            }
            finally { bitmap.UnlockBits(data); }
        }
        catch { return false; }
    }

    /// The same picture with a checkerboard baked behind it, for the
    /// one surface that cannot paint behind an image itself (a
    /// DataGridView image cell).  Opaque pictures come back as the
    /// very same bitmap; a transparent one is replaced and the
    /// original disposed, so the caller owns exactly one bitmap
    /// either way.  Display only: queue thumbnails are never sent
    /// anywhere, the job reads the copied source file.
    public static Bitmap CheckerboardIfTransparent(Bitmap bitmap, int cell = 8)
    {
        if (!HasTransparency(bitmap)) return bitmap;
        var result = new Bitmap(bitmap.Width, bitmap.Height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(result))
        {
            DrawCheckerboard(g, new Rectangle(0, 0, bitmap.Width, bitmap.Height), cell);
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.DrawImage(bitmap, 0, 0, bitmap.Width, bitmap.Height);
        }
        bitmap.Dispose();
        return result;
    }

    public static void DrawCheckerboard(Graphics g, Rectangle bounds, int cell = 12)
    {
        cell = Math.Max(2, cell);
        using var a = new SolidBrush(Color.FromArgb(58, 50, 42));
        using var b = new SolidBrush(Color.FromArgb(34, 29, 25));
        for (int y = bounds.Top; y < bounds.Bottom; y += cell)
            for (int x = bounds.Left; x < bounds.Right; x += cell)
                g.FillRectangle(((x - bounds.Left) / cell + (y - bounds.Top) / cell) % 2 == 0 ? a : b,
                    x, y, Math.Min(cell, bounds.Right - x), Math.Min(cell, bounds.Bottom - y));
    }
}


/// One fitted picture, painted by hand.  A PictureBox Paint handler
/// runs after the PictureBox has already drawn the image, so the old
/// background-result code had to cover that first draw with an opaque
/// checkerboard and draw the picture again -- and it only did it for
/// kind == "background".  This draws once, in order: the field, a
/// checkerboard behind the fitted picture rectangle only when the
/// decoded bitmap really has transparency, then the picture, so
/// semi-transparent edges blend with the checkerboard exactly once.
/// The checkerboard stops at the picture's own rectangle rather than
/// filling the well: transparent pixels are the picture, the
/// letterbox around it is not, and saying so is more honest.  No
/// picture yet means the plain field, so nothing flashes a
/// checkerboard while a thumbnail loads.  Bytes are decoded as they
/// arrive and never downscaled here; the only scaling is this paint,
/// at high-quality bicubic.
public sealed class NativeImagePreview : Control
{
    private Bitmap? _image;
    private bool _transparent;
    // The current image resampled once per paint size (2.2.4).
    // Rebuilding that resample on every repaint -- hover flips,
    // scroll steps, window moves -- was the results grid's
    // biggest steady cost, worst on session cards whose preview
    // still holds the full-size output.  The cache is a bitmap
    // the well's own size with the image resampled into it at
    // the very rectangle the paint uses, so the resample's
    // sampling lands on the same pixels the direct draw's did;
    // repaints then blit it 1:1 under the same clip, and what is
    // on screen does not change.  Transparent images keep the
    // direct draw: their checkerboard composite must not round
    // through an intermediate bitmap.
    private Bitmap? _scaled;
    private Rectangle _scaledRect;
    private Size _scaledWell;
    public bool IsNew;
    public bool Favorite;

    public NativeImagePreview()
    {
        DoubleBuffered = true;
        BackColor = Theme.Field;
        SetStyle(ControlStyles.ResizeRedraw, true);
    }

    /// Show a bitmap this control now owns (the previous one is
    /// disposed), or null for the empty well.  Transparency may be
    /// worked out by the caller on the thread that decoded the
    /// picture; either way it is worked out once, here or there,
    /// and cached for every paint.
    public void SetImage(Bitmap? image, bool? transparent = null)
    {
        if (!ReferenceEquals(_image, image))
        {
            _image?.Dispose();
            _scaled?.Dispose();
            _scaled = null;
            _scaledRect = Rectangle.Empty;
            _scaledWell = Size.Empty;
        }
        _image = image;
        _transparent = image != null
            && (transparent ?? NativeImages.HasTransparency(image));
        Invalidate();
    }

    /// The cached resample: the current image drawn once into a
    /// well-sized bitmap at the paint's own rectangle, rebuilt
    /// only when the image, the rectangle or the well changes.
    /// Null when the image already paints at its own size (the
    /// direct draw is then the same 1:1 copy).
    private Bitmap? ScaledFor(Rectangle rect, Size well)
    {
        if (_image == null || rect.Width < 1 || rect.Height < 1
            || well.Width < 1 || well.Height < 1) return null;
        if (_image.Width == rect.Width && _image.Height == rect.Height) return null;
        if (_scaled != null && _scaledRect == rect && _scaledWell == well) return _scaled;
        var fresh = new Bitmap(well.Width, well.Height, PixelFormat.Format32bppArgb);
        using (var cg = Graphics.FromImage(fresh))
        {
            cg.InterpolationMode = InterpolationMode.HighQualityBicubic;
            cg.PixelOffsetMode = PixelOffsetMode.Half;
            cg.CompositingQuality = CompositingQuality.HighQuality;
            cg.DrawImage(_image, rect);
        }
        _scaled?.Dispose();
        _scaled = fresh;
        _scaledRect = rect;
        _scaledWell = well;
        return _scaled;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        PanPaint.FillBackdrop(g, this);
        // H1 whole-tile hover: only the letterbox around the picture
        // lifts; the picture drawn over it below is untouched.
        PanPaint.Surface(g, ClientRectangle, PanPaint.Scale(this, 6f),
            Parent is NativeCard { Hovered: true } && BackColor == E1.PictureWell
                ? E1.PictureWellHover
                : BackColor.A > 0 ? BackColor : Theme.Field, null);
        if (_image != null && ClientSize.Width > 0 && ClientSize.Height > 0)
        {
            var scale = Math.Min((double)ClientSize.Width / _image.Width,
                (double)ClientSize.Height / _image.Height);
            int w = Math.Max(1, (int)Math.Round(_image.Width * scale));
            int h = Math.Max(1, (int)Math.Round(_image.Height * scale));
            var rect = new Rectangle((ClientSize.Width - w) / 2, (ClientSize.Height - h) / 2, w, h);
            var oldClip = g.Clip;
            using (var path = PanPaint.Path(ClientRectangle, PanPaint.Scale(this, 6f))) g.SetClip(path);
            if (_transparent) NativeImages.DrawCheckerboard(g, rect, Ui.Px(this, 16));
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.CompositingQuality = CompositingQuality.HighQuality;
            if (!_transparent && ScaledFor(rect, ClientSize) is { } scaled)
                g.DrawImage(scaled, new Rectangle(0, 0, ClientSize.Width, ClientSize.Height));
            else
                g.DrawImage(_image, rect);
            g.Clip = oldClip;
        }
        if (IsNew)
        {
            using var f = E1.Unit(this) is { } u ? Theme.FontPx((float)(13 * u), bold: true) : Theme.Font(8.5f, bold: true);
            var r = new Rectangle(PanPaint.Px(this, 8), PanPaint.Px(this, 8), PanPaint.Px(this, 58), PanPaint.Px(this, 26));
            PanPaint.Surface(g, r, PanPaint.Scale(this, 5f), PanPaint.Primary, null);
            TextRenderer.DrawText(g, "NEW", f, r, E1.OnAccent,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }
        if (Favorite)
        {
            using var f = E1.Unit(this) is { } u ? Theme.FontPx((float)(18 * u), bold: true) : Theme.Font(13f, bold: true);
            TextRenderer.DrawText(g, "★", f,
                new Rectangle(Width - PanPaint.Px(this, 40), PanPaint.Px(this, 6), PanPaint.Px(this, 34), PanPaint.Px(this, 34)),
                Theme.Accent, TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPrefix);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _image?.Dispose(); _scaled?.Dispose(); }
        _image = null;
        _scaled = null;
        base.Dispose(disposing);
    }
}

// ---- the design system -----------------------------------------------------
//
// Every control panhead2016 touches, painted by hand from Theme's tokens
// (Common.cs).  WinForms' own flat buttons, white combo arrows and
// harsh solid-amber chips are what he called "pretty ugly"; this is
// the replacement: softly lifted surfaces, a subtle 1px line, rounded
// corners, amber only where it means something, and line icons drawn
// in code -- no emoji, no icon font, no pictures to go missing.
//
// Rules the painting below keeps, because the layout system
// (UiLayout.cs) and panhead2016's 2026-12-14 repaint video both depend on
// them:
//   * Geometry is the caller's.  Controls paint inside the bounds they
//     are given and never size, move or relayout themselves, so a
//     progress tick still invalidates nothing beyond the bar and the
//     labels whose text changed.  Hover/press/focus invalidate the
//     one control, never a parent.
//   * Opaque, always.  A rounded control first fills its whole
//     rectangle with the colour actually behind it (PanPaint.Backdrop
//     walks up to the first opaque parent), so corners are clean on
//     the window, on a card and in a transparent row alike, and a
//     control that moves during layout leaves no ghost outline --
//     transparent controls are what did that.
//   * Fonts are points and already render at the monitor's DPI; every
//     fixed pixel in a paint method (radius, inset, icon, dot) goes
//     through DeviceDpi/96, so 200% looks like 100%, only bigger.
//   * Text is TextRenderer with the same flags Ui.MeasureHeight
//     measures with, in the rectangle the measurement reserved, so a
//     wrapped label that was measured to fit also paints to fit.

public static class NativeUi
{
    public static readonly Color Line = Theme.Line;
    public static readonly Color Field = Theme.Field;
    /// "Running" blue, muted to sit with the amber instead of shouting.
    public static readonly Color Accent2 = Color.FromArgb(240, 181, 107);
    public static readonly Color Good = Color.FromArgb(74, 200, 140);
    public static readonly Color Bad = Color.FromArgb(238, 123, 114);
    /// Quieter than Muted, still 4.7:1 or better on every surface.
    public static readonly Color Faint = Color.FromArgb(157, 142, 125);

    public static Label Text(string text, float size = 10f, bool bold = false, bool muted = false) =>
        new ResponsiveLabel
        {
            Text = text, AutoSize = false, Font = Theme.Font(size, bold),
            ForeColor = muted ? Theme.Muted : Theme.Text, BackColor = Color.Transparent,
            TextAlign = ContentAlignment.TopLeft,
        };

    public static Button Button(string text, bool primary = false, bool danger = false) =>
        new PanButton(text, primary, danger);

    /// Dark all the way down: closed field, dropdown rows and the
    /// arrow are owner-drawn (PanComboBox below).
    public static ComboBox Combo()
    {
        var c = new PanComboBox();
        Ui.WireCombo(c);
        return c;
    }

    public static TextBox Box(bool multiline = false)
    {
        // A real TextBox, deliberately: the prompt is the most-used
        // control in the program, and caret, selection, IME, undo and
        // spell-check are worth more than rounded corners.  It gets
        // the inset field colour, a comfortable font and Windows' own
        // dark scrollbar instead of the white one.
        var t = new PanTextBox
        {
            BackColor = Field, ForeColor = Theme.Text, Font = Theme.Font(10.5f),
            BorderStyle = BorderStyle.FixedSingle,
            Multiline = multiline,
        };
        if (multiline) { t.ScrollBars = ScrollBars.Vertical; t.AcceptsReturn = true; }
        Theme.DarkScrollbars(t);
        return t;
    }

    public static NumericUpDown Number(int min, int max, int value)
    {
        var n = new NumericUpDown
        {
            Minimum = min, Maximum = max, Value = Math.Clamp(value, min, max),
            BackColor = Field, ForeColor = Theme.Text, Font = Theme.Font(10f),
            BorderStyle = BorderStyle.FixedSingle,
        };
        Theme.DarkScrollbars(n);
        return n;
    }

    public static CheckBox Check(string text) => new ResponsiveCheckBox
    {
        Text = text, AutoSize = false, Font = Theme.Font(10f), ForeColor = Theme.Text,
        BackColor = Color.Transparent, TextAlign = ContentAlignment.TopLeft,
    };

    /// A wrapping button/chip row (UiLayout.cs RowPanel).  Hand-placed
    /// by default; pass DockStyle.Top/Bottom for a dialog footer or a
    /// card's actions, with its padding in logical units.
    public static RowPanel Row(DockStyle dock = DockStyle.None,
        Padding? padding = null, bool alignRight = false) => new()
    {
        Dock = dock, LogicalPadding = padding ?? new Padding(0), AlignRight = alignRight,
    };

    public static void StyleDialog(Form form, string title, int width, int height)
    {
        Theme.Style(form);
        form.Text = title;
        Ui.Window(form, width, height, Math.Min(width, 480), Math.Min(height, 340));
        form.StartPosition = FormStartPosition.CenterParent;
        form.ShowInTaskbar = false;
        form.KeyPreview = true;
        form.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape
                && form.ActiveControl is not ComboBox { DroppedDown: true })
            { e.Handled = true; form.Close(); }
        };
        WheelRouting.Attach(form);
    }
}

/// A real TextBox whose placeholder is readable.  The native
/// placeholder is system grey, which made Seed "Random" look disabled
/// in a cast-iron field (real Windows, 2026-12-16); this paints the
/// same words over it in the muted token after each WM_PAINT.  Caret,
/// selection, IME and undo stay the native control's.
internal sealed class PanTextBox : TextBox
{
    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (m.Msg == 0x000F && IsHandleCreated && Text.Length == 0
            && !string.IsNullOrEmpty(PlaceholderText) && Width > 0 && Height > 0)
        {
            using var g = Graphics.FromHwnd(Handle);
            using (var bg = new SolidBrush(BackColor)) g.FillRectangle(bg, ClientRectangle);
            TextRenderer.DrawText(g, PlaceholderText, Font,
                new Rectangle(1, 0, Math.Max(1, Width - 2), Height), Theme.Muted,
                (Multiline ? TextFormatFlags.WordBreak | TextFormatFlags.Top
                           : TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis
                             | TextFormatFlags.VerticalCenter)
                    | TextFormatFlags.NoPrefix);
        }
    }
}

/// Shared painting: the state colours derived from Theme, DPI scaling,
/// rounded surfaces, focus rings and text alignment.  One place, so a
/// button, a task card and a size choice can never drift into three
/// slightly different ambers.
internal static class PanPaint
{
    internal const ControlStyles Painted = ControlStyles.UserPaint
        | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
        | ControlStyles.ResizeRedraw;

    // Text that is present but not the headline: an unpicked chip, a
    // task title before it is chosen.  Brighter than Muted, because
    // "not picked" must not look like "not available".
    internal static readonly Color SoftText = Color.FromArgb(225, 215, 200);
    internal static readonly Color HoverLine = Color.FromArgb(102, 85, 68);
    // The solid amber, primary buttons and the skillet tile only.
    // Deeper than Theme.Accent so white text on it is 5.4:1, and its
    // hover is a step lighter rather than a different colour.
    internal static readonly Color Primary = Color.FromArgb(217, 142, 50);
    internal static readonly Color PrimaryHover = Color.FromArgb(230, 157, 70);
    internal static readonly Color PrimaryPressed = Color.FromArgb(190, 118, 38);
    internal static readonly Color PrimaryLine = Color.FromArgb(217, 142, 50);
    // Selected, hovered/pressed: the AccentSoft tint breathing a little.
    internal static readonly Color AccentHover = Color.FromArgb(70, 49, 27);
    internal static readonly Color AccentPressed = Color.FromArgb(50, 35, 20);
    internal static readonly Color AccentLine = Color.FromArgb(217, 142, 50);
    // Danger is red text on a normal surface, never a red block; the
    // fill only warms up under the pointer.
    internal static readonly Color DangerLine = Color.FromArgb(110, 68, 58);
    internal static readonly Color DangerHover = Color.FromArgb(64, 38, 32);
    internal static readonly Color DangerHoverLine = Color.FromArgb(160, 92, 78);
    // Disabled: flatter and quieter, still plainly readable.
    internal static readonly Color DisabledFill = Color.FromArgb(30, 26, 22);
    internal static readonly Color DisabledLine = Color.FromArgb(56, 48, 40);
    internal static readonly Color DisabledText = Color.FromArgb(170, 156, 139);

    internal static float Scale(Control c, float logical) => logical * (float)(E1.Unit(c) ?? c.DeviceDpi / 96.0);
    internal static int Px(Control c, int logical) => Ui.Px(c, logical);

    internal static Color Blend(Color a, Color b, float t) => Color.FromArgb(
        (int)Math.Round(a.R + (b.R - a.R) * t),
        (int)Math.Round(a.G + (b.G - a.G) * t),
        (int)Math.Round(a.B + (b.B - a.B) * t));

    /// The colour actually behind this control: the first opaque
    /// parent (rows are transparent, hosts and cards are not), else
    /// the window colour.  Every rounded control fills its rectangle
    /// with this before it draws itself.
    internal static Color Backdrop(Control c)
    {
        for (var p = c.Parent; p != null; p = p.Parent)
        {
            // A hovered tile paints Surface2 whatever its BackColor
            // says, so a child's rounded corners sit on the hover
            // colour, not a stale rectangle of the resting one.
            if (p is NativeCard { Hovered: true }) return Theme.Surface2;
            if (p.BackColor.A > 0) return p.BackColor;
        }
        return Theme.Bg;
    }

    /// Fill a rectangle opaquely, edge pixels included.  GDI+
    /// anti-aliasing makes the top/left row of an integer rectangle
    /// only partly opaque, so a hovered control kept a 1px ghost of
    /// its old border there on real Windows (inactive tabs, 2026-12-17)
    /// however often it repainted.  Backdrops are never anti-aliased.
    internal static void FillExact(Graphics g, Rectangle r, Color color)
    {
        var smoothing = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.None;
        using (var brush = new SolidBrush(color)) g.FillRectangle(brush, r);
        g.SmoothingMode = smoothing;
    }

    internal static void FillBackdrop(Graphics g, Control c) =>
        FillExact(g, c.ClientRectangle, Backdrop(c));

    internal static GraphicsPath Path(RectangleF r, float radius)
    {
        var path = new GraphicsPath();
        float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        if (d <= 0.5f || r.Width <= 0 || r.Height <= 0) { path.AddRectangle(r); return path; }
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    /// A filled rounded surface with its 1px line inside the bounds.
    /// Radius and line width are device pixels (callers scale them).
    internal static void Surface(Graphics g, Rectangle bounds, float radius,
        Color fill, Color? line = null, float lineWidth = 1f)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0) return;
        using (var path = Path(bounds, radius))
        using (var brush = new SolidBrush(fill))
            g.FillPath(brush, path);
        if (line is not { } edge) return;
        float inset = lineWidth / 2f;
        var r = new RectangleF(bounds.X + inset, bounds.Y + inset,
            bounds.Width - lineWidth, bounds.Height - lineWidth);
        using var ring = Path(r, Math.Max(0, radius - inset));
        using var pen = new Pen(edge, lineWidth);
        g.DrawPath(pen, ring);
    }

    /// Keyboard focus, impossible to miss and in the same language as
    /// selection: an amber ring just inside the edge.  Mouse users
    /// never see a dotted rectangle; Tab users always know where they
    /// are.
    // Focus rings are for the keyboard only.  WinForms' ShowFocusCues
    // said yes after a mouse click on real Windows, which left ghost
    // outlines round tabs and a stray line in a card
    // (2026-12-16).  One message filter remembers how focus last
    // moved: Tab or an arrow means keyboard, a mouse press means not.
    internal static bool KeyboardFocus;
    static PanPaint() => Application.AddMessageFilter(new InputKind());
    private sealed class InputKind : IMessageFilter
    {
        public bool PreFilterMessage(ref Message m)
        {
            if (m.Msg == 0x0100)   // WM_KEYDOWN
            {
                int key = (int)m.WParam;
                if (key is 0x09 or 0x25 or 0x26 or 0x27 or 0x28) KeyboardFocus = true;
            }
            else if (m.Msg is 0x0201 or 0x0204 or 0x0207) KeyboardFocus = false;
            return false;
        }
    }

    internal static void FocusRing(Graphics g, Control c, float radius, Color color)
    {
        if (!KeyboardFocus) return;
        float inset = Scale(c, 2.5f);
        var r = new RectangleF(inset, inset,
            c.ClientSize.Width - inset * 2, c.ClientSize.Height - inset * 2);
        using var path = Path(r, Math.Max(0, radius - inset));
        using var pen = new Pen(color, Math.Max(1f, Scale(c, 1.5f)));
        g.DrawPath(pen, path);
    }

    /// The picked/unpicked palette chips, task cards and size choices
    /// share: an amber tint with an amber edge when picked, a plain
    /// lifted surface when not, one step brighter under the pointer.
    internal static (Color Fill, Color Line) Selectable(bool active, bool enabled, PanInteraction s)
    {
        if (!enabled)
            return (active ? Color.FromArgb(52, 39, 24) : DisabledFill, DisabledLine);
        if (active)
            return (s.Pressed ? AccentPressed : s.Hover ? AccentHover : Theme.AccentSoft, AccentLine);
        return (s.Pressed ? Theme.Surface : s.Hover ? Theme.Surface2 : Theme.Surface,
            s.Hover || s.Pressed ? HoverLine : Theme.Line);
    }

    /// The small filled dot that says "this one" even at a glance, or
    /// for anyone who does not read the tint as selection.
    internal static void Dot(Graphics g, Control c, float centerX, float centerY, Color color)
    {
        float r = Math.Max(2.5f, Scale(c, 3.5f));
        using var brush = new SolidBrush(color);
        g.FillEllipse(brush, centerX - r, centerY - r, r * 2, r * 2);
    }

    internal static TextFormatFlags Align(ContentAlignment a) =>
        (a is ContentAlignment.TopCenter or ContentAlignment.MiddleCenter or ContentAlignment.BottomCenter
            ? TextFormatFlags.HorizontalCenter
            : a is ContentAlignment.TopRight or ContentAlignment.MiddleRight or ContentAlignment.BottomRight
                ? TextFormatFlags.Right : TextFormatFlags.Left)
        | (a is ContentAlignment.MiddleLeft or ContentAlignment.MiddleCenter or ContentAlignment.MiddleRight
            ? TextFormatFlags.VerticalCenter
            : a is ContentAlignment.BottomLeft or ContentAlignment.BottomCenter or ContentAlignment.BottomRight
                ? TextFormatFlags.Bottom : TextFormatFlags.Top);

    /// Wrapped height on this control's own device context, finite
    /// proposed height, never negative and never absurd.
    internal static int TextHeight(Graphics g, string? text, Font font, int width, TextFormatFlags flags) =>
        string.IsNullOrEmpty(text) || width <= 0 ? 0
            : Math.Clamp(TextRenderer.MeasureText(g, text, font,
                new Size(width, 8192), flags | TextFormatFlags.NoPrefix).Height, 1, 8192);

    internal static void Prepare(Button b)
    {
        b.FlatStyle = FlatStyle.Flat;
        b.FlatAppearance.BorderSize = 0;
        b.UseVisualStyleBackColor = false;
        b.Cursor = Cursors.Hand;
    }
}

/// Hover/pressed tracking for a hand-painted control.  Invalidates
/// that control only, and only when the state really changed.
internal sealed class PanInteraction
{
    private readonly Control _c;
    private bool _hover, _pressed;
    internal bool Hover => _hover && _c.Enabled;
    internal bool Pressed => _pressed && _c.Enabled;

    internal PanInteraction(Control c)
    {
        _c = c;
        c.MouseEnter += (_, _) => Set(ref _hover, true);
        c.MouseLeave += (_, _) => { Set(ref _hover, false); Set(ref _pressed, false); };
        c.MouseDown += (_, e) => { if (e.Button == MouseButtons.Left) Set(ref _pressed, true); };
        c.MouseUp += (_, _) => Set(ref _pressed, false);
        c.KeyDown += (_, e) => { if (e.KeyCode == Keys.Space) Set(ref _pressed, true); };
        c.KeyUp += (_, e) => { if (e.KeyCode == Keys.Space) Set(ref _pressed, false); };
        c.GotFocus += (_, _) => _c.Invalidate();
        c.LostFocus += (_, _) => { Set(ref _pressed, false); _c.Invalidate(); };
        c.EnabledChanged += (_, _) => { _hover = _pressed = false; _c.Invalidate(); };
        // A new parent can mean a new colour behind the rounded corners.
        c.ParentChanged += (_, _) => _c.Invalidate();
    }

    private void Set(ref bool field, bool value)
    {
        if (field == value) return;
        field = value;
        _c.Invalidate();
    }
}

/// The ordinary button: a lifted surface, one line, rounded corners.
/// Primary is the one solid amber on a screen; danger is red text
/// that only warms up under the pointer.  Still a Button in every way
/// that matters -- Click, Tab, Space, Enter, AcceptButton, mnemonics
/// off -- and Ui.ButtonSize measures it exactly as before, because
/// the authored Padding is sizing air and the label is painted into
/// the whole button (see UiLayout.cs on why that matters).
public sealed class PanButton : Button
{
    private readonly PanInteraction _state;
    private bool _primary, _danger;

    public bool Primary
    {
        get => _primary;
        set
        {
            if (_primary == value) return;
            _primary = value;
            BackColor = DefaultFill;
            if (!_danger) ForeColor = value ? E1.OnAccent : Theme.Text;
            Invalidate();
        }
    }
    public bool Danger
    {
        get => _danger;
        set
        {
            if (_danger == value) return;
            _danger = value;
            ForeColor = value ? NativeUi.Bad : Theme.Text;
            Invalidate();
        }
    }
    private Color DefaultFill => _primary ? PanPaint.Primary : Theme.Surface;

    public PanButton(string text, bool primary = false, bool danger = false)
    {
        _primary = primary; _danger = danger;
        Text = text;
        Font = Theme.Font(10f, primary);
        AutoSize = true;
        Padding = new Padding(14, 8, 14, 8);
        Margin = new Padding(0, 0, 8, 6);
        BackColor = DefaultFill;
        ForeColor = danger ? NativeUi.Bad : primary ? E1.OnAccent : Theme.Text;
        PanPaint.Prepare(this);
        SetStyle(PanPaint.Painted, true);
        DoubleBuffered = true;
        _state = new PanInteraction(this);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        PanPaint.FillBackdrop(g, this);
        bool hover = _state.Hover, pressed = _state.Pressed;
        Color fill, line, text;
        if (!Enabled)
        {
            // Readable, not vanished: Generate greyed out mid-job still
            // says Generate.
            fill = _primary ? E1.GenerateOff : PanPaint.DisabledFill;
            line = _primary ? E1.GenerateOff : PanPaint.DisabledLine;
            text = _primary ? E1.GenerateOffText
                : _danger ? Color.FromArgb(205, 150, 138) : PanPaint.DisabledText;
        }
        else if (_primary)
        {
            fill = pressed ? PanPaint.PrimaryPressed : hover ? PanPaint.PrimaryHover : PanPaint.Primary;
            line = PanPaint.PrimaryLine;
            text = ForeColor;
        }
        else if (_danger)
        {
            fill = pressed ? Color.FromArgb(56, 34, 29) : hover ? PanPaint.DangerHover : Theme.Surface;
            line = hover || pressed ? PanPaint.DangerHoverLine : PanPaint.DangerLine;
            text = ForeColor;
        }
        else
        {
            fill = pressed ? Theme.Surface : hover ? Theme.Surface2 : Theme.Surface;
            line = IsDefault ? PanPaint.AccentLine
                : hover || pressed ? PanPaint.HoverLine : Theme.Line;
            text = ForeColor;
        }
        // A caller that deliberately recoloured the button keeps its
        // colour, with the same hover/press steps applied to it.
        if (Enabled && BackColor.A > 0 && BackColor != DefaultFill)
            fill = pressed ? PanPaint.Blend(BackColor, Color.Black, 0.10f)
                : hover ? PanPaint.Blend(BackColor, Color.White, 0.08f) : BackColor;

        float radius = PanPaint.Scale(this, 6f);
        // Hover/press are colour only, in exactly these bounds: the
        // old 1-unit lift painted the top border outside the control
        // (clipped) and jumped the label (real Windows, 2026-12-17).
        PanPaint.Surface(g, ClientRectangle, radius, fill, line,
            Math.Max(1f, PanPaint.Scale(this, 1f)));
        // Air inside the edge, more on the side the text hangs from
        // (Advanced is a left-aligned toggle).  Ui.ButtonSize already
        // reserved the authored padding plus slack around the measured
        // label, and a capped, wrapping label was measured narrower
        // than this rectangle, so nothing here can clip it.
        bool left = TextAlign is ContentAlignment.TopLeft or ContentAlignment.MiddleLeft or ContentAlignment.BottomLeft;
        bool right = TextAlign is ContentAlignment.TopRight or ContentAlignment.MiddleRight or ContentAlignment.BottomRight;
        int l = PanPaint.Px(this, left ? 14 : 8), r = PanPaint.Px(this, right ? 14 : 8);
        int v = PanPaint.Px(this, 3);
        TextRenderer.DrawText(g, Text, Font,
            new Rectangle(l, v, Math.Max(1, Width - l - r), Math.Max(1, Height - v * 2)),
            text, TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | PanPaint.Align(TextAlign));
        if (Focused && ShowFocusCues)
            PanPaint.FocusRing(g, this, radius, _primary ? Theme.AccentText : Theme.Accent);
    }
}

/// A pill toggle.  Picked is an amber tint with an amber edge and
/// amber text, not the old solid amber block; unpicked is a plain
/// surface in near-white, so the row reads as choices, not as one
/// live button among dead ones.
public sealed class NativeChip : Button
{
    private readonly PanInteraction _state;
    private readonly bool _quiet;
    private bool _active;
    public string Key { get; }
    public bool Active
    {
        get => _active;
        set
        {
            if (_active == value) return;
            _active = value;
            BackColor = value ? Theme.AccentSoft : Theme.Surface;
            ForeColor = value ? Theme.AccentText : PanPaint.SoftText;
            Invalidate();
        }
    }

    public NativeChip(string key, string text, bool quiet = false)
    {
        Key = key; Text = text; _quiet = quiet;
        Font = Theme.Font(quiet ? 9.5f : 10.5f, bold: true);
        AutoSize = true;
        Padding = new Padding(16, quiet ? 6 : 8, 16, quiet ? 6 : 8);
        Margin = new Padding(0, 0, 8, 6);
        BackColor = Theme.Surface;
        ForeColor = PanPaint.SoftText;
        PanPaint.Prepare(this);
        SetStyle(PanPaint.Painted, true);
        DoubleBuffered = true;
        _state = new PanInteraction(this);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        PanPaint.FillBackdrop(g, this);
        var (fill, line) = PanPaint.Selectable(_active, Enabled, _state);
        if (_quiet && !_active && Enabled && !_state.Hover && !_state.Pressed) fill = Theme.Panel;
        float radius = Height / 2f;
        PanPaint.Surface(g, ClientRectangle, radius, fill, line,
            Math.Max(1f, PanPaint.Scale(this, _active ? 1.25f : 1f)));
        int inset = PanPaint.Px(this, 8);
        TextRenderer.DrawText(g, Text, Font,
            new Rectangle(inset, 0, Math.Max(1, Width - inset * 2), Height),
            !Enabled ? PanPaint.DisabledText
                : _active ? Theme.AccentText
                : _state.Hover ? Theme.Text : PanPaint.SoftText,
            TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix
                | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        if (Focused && ShowFocusCues) PanPaint.FocusRing(g, this, radius, Theme.Accent);
    }
}

/// One job panhead2016 can pick, as a card: a line icon in a quiet tile,
/// the job's name, and one short line saying what it does.  This is
/// the control the task-first window is built from, so it carries its
/// own explanation instead of needing a paragraph under a row of
/// chips.  The caller sets the bounds (about 64-76 logical px tall,
/// two to a row); the text block centres itself, the detail wraps and
/// ellipsises rather than spilling, and the picked card is an amber
/// tint, an amber edge and a dot -- never a solid amber slab.
public sealed class PanTaskButton : Button
{
    private readonly PanInteraction _state;
    // No hover timer: the E1 plain-text tab dropped the icon tricks
    // but a 16ms timer still invalidated the tab for the whole hover,
    // which flickered on real Windows (2026-12-17).  Hover is one
    // repaint, colour only, through PanInteraction.
    private string _detail, _icon;
    private bool _active;
    public string Key { get; }
    public string Icon
    {
        get => _icon;
        set { if (_icon == value) return; _icon = value ?? ""; Invalidate(); }
    }
    public string Detail
    {
        get => _detail;
        set { if (_detail == value) return; _detail = value ?? ""; Invalidate(); }
    }
    public bool Active
    {
        get => _active;
        set
        {
            if (_active == value) return;
            _active = value;
            BackColor = value ? Theme.AccentSoft : Theme.Surface;
            Invalidate();
        }
    }

    public PanTaskButton(string key, string text, string detail, string icon)
    {
        Key = key; Text = text; _detail = detail ?? ""; _icon = icon ?? "";
        Font = Theme.Font(11f, bold: true);
        AutoSize = false;
        Padding = new Padding(14, 10, 14, 10);
        Margin = new Padding(0);
        BackColor = Theme.Surface;
        ForeColor = Theme.Text;
        TextAlign = ContentAlignment.MiddleLeft;
        PanPaint.Prepare(this);
        SetStyle(PanPaint.Painted, true);
        DoubleBuffered = true;
        _state = new PanInteraction(this);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        // E1: a plain-text tab.  No icon, no detail line -- the picked
        // tab is an amber-tinted pill, the rest are quiet text, and
        // hover is colour only, in exactly these bounds.
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        PanPaint.FillBackdrop(g, this);
        float radius = PanPaint.Scale(this, 7f);
        if (_active || _state.Hover || _state.Pressed)
            PanPaint.Surface(g, ClientRectangle, radius,
                _active ? Theme.AccentSoft : Theme.Surface,
                _active ? Theme.Accent : Theme.Line,
                Math.Max(1f, PanPaint.Scale(this, 1f)));
        TextRenderer.DrawText(g, Text, Font, ClientRectangle,
            !Enabled ? PanPaint.DisabledText : _active || _state.Hover ? Theme.Text : Theme.Muted,
            TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix
                | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        if (Focused && ShowFocusCues) PanPaint.FocusRing(g, this, radius, Theme.Accent);
    }
}

/// A choice in a grid: a name, and under it the one fact that decides
/// it (7680 x 2160, "the whole photo", and so on).  Same picked
/// language as the task cards, smaller and centred, so a size grid
/// and a task grid read as one window.
public sealed class PanChoiceButton : Button
{
    private readonly PanInteraction _state;
    private string _detail;
    private bool _active;
    public string Key { get; }
    public string Detail
    {
        get => _detail;
        set { if (_detail == value) return; _detail = value ?? ""; Invalidate(); }
    }
    public bool Active
    {
        get => _active;
        set
        {
            if (_active == value) return;
            _active = value;
            BackColor = value ? Theme.AccentSoft : Theme.Surface;
            Invalidate();
        }
    }

    public PanChoiceButton(string key, string text, string detail = "")
    {
        Key = key; Text = text; _detail = detail ?? "";
        Font = Theme.Font(10.5f, bold: true);
        AutoSize = false;
        Padding = new Padding(12, 8, 12, 8);
        Margin = new Padding(0);
        BackColor = Theme.Surface;
        ForeColor = Theme.Text;
        PanPaint.Prepare(this);
        SetStyle(PanPaint.Painted, true);
        DoubleBuffered = true;
        _state = new PanInteraction(this);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        PanPaint.FillBackdrop(g, this);
        int Px(int v) => PanPaint.Px(this, v);
        var (fill, line) = PanPaint.Selectable(_active, Enabled, _state);
        float radius = PanPaint.Scale(this, 7f);
        PanPaint.Surface(g, ClientRectangle, radius, fill, line,
            Math.Max(1f, PanPaint.Scale(this, _active ? 1.5f : 1f)));

        // Room reserved both sides is reserved on both sides, picked or not,
        // so a centred name never shifts when it is chosen.
        int width = Math.Max(1, Width - Px(22));
        int detailWidth = Math.Max(1, Width - Px(16));
        int title = PanPaint.TextHeight(g, Text, Font, width, TextFormatFlags.WordBreak);
        using var detailFont = Font.Unit == GraphicsUnit.Pixel
            ? Theme.FontPx(Math.Max(7f, Font.Size * 0.8f)) : Theme.Font(9f);
        int detail = PanPaint.TextHeight(g, _detail, detailFont, detailWidth, TextFormatFlags.WordBreak);
        int gap = detail > 0 ? Px(2) : 0;
        int room = Math.Max(1, Height - Px(6));
        if (title + gap + detail > room)
        {
            // A narrow grid wraps "Remove background" and its detail
            // both.  Keep at least one detail line and ellipsise the
            // rest, rather than squeezing the detail out entirely.
            int oneDetail = detail > 0
                ? PanPaint.TextHeight(g, "Ag", detailFont, detailWidth, TextFormatFlags.SingleLine) : 0;
            title = Math.Min(title, Math.Max(1, room - gap - oneDetail));
            detail = Math.Min(detail, Math.Max(0, room - title - gap));
            if (detail == 0) gap = 0;
        }
        int y = Math.Max(Px(4), (Height - title - gap - detail) / 2);
        TextRenderer.DrawText(g, Text, Font,
            new Rectangle((Width - width) / 2, y, width, title),
            !Enabled ? PanPaint.DisabledText : _active || _state.Hover ? Theme.Text : PanPaint.SoftText,
            TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix
                | TextFormatFlags.HorizontalCenter);
        if (detail > 0)
            TextRenderer.DrawText(g, _detail, detailFont,
                new Rectangle((Width - detailWidth) / 2, y + title + gap, detailWidth, detail),
                !Enabled ? Color.FromArgb(157, 142, 125)
                    : _active ? Theme.AccentText : Theme.Muted,
                TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix
                    | TextFormatFlags.HorizontalCenter);
        if (Focused && ShowFocusCues) PanPaint.FocusRing(g, this, radius, Theme.Accent);
    }
}

/// The line icons, drawn in code on a 24-unit grid: one stroke
/// weight, round caps, nothing filled in but a dot or two.  No emoji
/// (they render as somebody else's cartoon), no icon font to be
/// missing on panhead2016's PC, no bitmaps to go soft at 200%.  `width`
/// is the stroke in device pixels, like a Pen's, so a caller that
/// already scaled it for DPI gets exactly that stroke at any size.
public static class PanIcons
{
    public static void Draw(Graphics g, string icon, Rectangle bounds, Color color, float width = 1.7f)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0) return;
        var state = g.Save();
        try
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float side = Math.Min(bounds.Width, bounds.Height);
            g.TranslateTransform(bounds.X + (bounds.Width - side) / 2f,
                bounds.Y + (bounds.Height - side) / 2f);
            g.ScaleTransform(side / 24f, side / 24f);
            using var pen = new Pen(color, Math.Max(0.5f, width) * 24f / side)
                { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            using var brush = new SolidBrush(color);

            PointF P(float x, float y) => new(x, y);
            void Line(float x1, float y1, float x2, float y2) => g.DrawLine(pen, x1, y1, x2, y2);
            void Lines(params PointF[] points) => g.DrawLines(pen, points);
            void Rect(float x, float y, float w, float h, float r)
            {
                using var p = PanPaint.Path(new RectangleF(x, y, w, h), r);
                g.DrawPath(pen, p);
            }
            void Circle(float cx, float cy, float r) => g.DrawEllipse(pen, cx - r, cy - r, r * 2, r * 2);
            void Dot(float cx, float cy, float r) => g.FillEllipse(brush, cx - r, cy - r, r * 2, r * 2);
            void Curve(Action<GraphicsPath> build)
            {
                using var p = new GraphicsPath();
                build(p);
                g.DrawPath(pen, p);
            }
            // A four-point sparkle: concave sides, points at the compass.
            void Sparkle(float cx, float cy, float r)
            {
                float c = r * 0.22f;
                Curve(p =>
                {
                    p.AddBezier(cx, cy - r, cx + c, cy - c, cx + c, cy - c, cx + r, cy);
                    p.AddBezier(cx + r, cy, cx + c, cy + c, cx + c, cy + c, cx, cy + r);
                    p.AddBezier(cx, cy + r, cx - c, cy + c, cx - c, cy + c, cx - r, cy);
                    p.AddBezier(cx - r, cy, cx - c, cy - c, cx - c, cy - c, cx, cy - r);
                    p.CloseFigure();
                });
            }
            void Photo()
            {
                Rect(3.5f, 5f, 17f, 14f, 2f);
                Circle(8.6f, 9.6f, 1.7f);
                Lines(P(5f, 17.4f), P(10f, 12.6f), P(13f, 15.4f), P(15.4f, 13f), P(19f, 17.4f));
            }

            switch ((icon ?? "").Trim().ToLowerInvariant().Replace('_', '-').Replace(' ', '-'))
            {
                case "wallpaper" or "extend" or "monitor" or "screen":
                    Rect(3f, 4.5f, 18f, 12.5f, 2f);
                    Dot(17f, 8.2f, 0.95f);
                    Lines(P(5.5f, 14.6f), P(9.5f, 10.8f), P(12f, 13.2f), P(14.2f, 11.2f), P(18.5f, 14.6f));
                    Line(12f, 17f, 12f, 19.8f);
                    Line(8.5f, 20.4f, 15.5f, 20.4f);
                    break;
                case "edit" or "pencil":
                    Lines(P(4f, 20f), P(5.2f, 14.8f), P(14.8f, 5.2f), P(18.8f, 9.2f), P(9.2f, 18.8f), P(4f, 20f));
                    Line(5.2f, 14.8f, 9.2f, 18.8f);
                    Line(12.8f, 7.2f, 16.8f, 11.2f);
                    break;
                case "create" or "sparkle" or "sparkles" or "auto" or "wand" or "generate":
                    Sparkle(10.4f, 13.2f, 7.6f);
                    Sparkle(18.2f, 5.8f, 3.1f);
                    break;
                case "plus" or "add":
                    Line(12f, 5f, 12f, 19f);
                    Line(5f, 12f, 19f, 12f);
                    break;
                case "upscale" or "expand" or "bigger":
                    Lines(P(9f, 4f), P(4f, 4f), P(4f, 9f));
                    Lines(P(15f, 4f), P(20f, 4f), P(20f, 9f));
                    Lines(P(20f, 15f), P(20f, 20f), P(15f, 20f));
                    Lines(P(9f, 20f), P(4f, 20f), P(4f, 15f));
                    Line(9.6f, 14.4f, 14.4f, 9.6f);
                    Lines(P(11.2f, 9.6f), P(14.4f, 9.6f), P(14.4f, 12.8f));
                    Lines(P(12.8f, 14.4f), P(9.6f, 14.4f), P(9.6f, 11.2f));
                    break;
                case "drop" or "upload" or "import":
                    Line(12f, 3.5f, 12f, 14f);
                    Lines(P(7.6f, 10f), P(12f, 14.4f), P(16.4f, 10f));
                    Lines(P(4f, 15f), P(4f, 19.5f), P(20f, 19.5f), P(20f, 15f));
                    break;
                case "download" or "save":
                    Line(12f, 4f, 12f, 15f);
                    Lines(P(7.6f, 11f), P(12f, 15.4f), P(16.4f, 11f));
                    Line(4.5f, 20f, 19.5f, 20f);
                    break;
                case "folder":
                    Lines(P(3.5f, 18.5f), P(3.5f, 6.5f), P(9f, 6.5f), P(11f, 9f),
                        P(20.5f, 9f), P(20.5f, 18.5f), P(3.5f, 18.5f));
                    break;
                case "check" or "done" or "ok":
                    Lines(P(5f, 12.8f), P(10f, 17.8f), P(19f, 6.8f));
                    break;
                case "close" or "x" or "cancel":
                    Line(6.5f, 6.5f, 17.5f, 17.5f);
                    Line(17.5f, 6.5f, 6.5f, 17.5f);
                    break;
                case "skillet" or "pan" or "pangen":
                    // From above, the way a skillet is unmistakable at
                    // 24px: the pan, its inner ring, and the handle
                    // Flat, like the logo.
                    Circle(9.4f, 14.6f, 7.4f);
                    Circle(9.4f, 14.6f, 4.8f);
                    using (var handle = new Pen(color, pen.Width * 1.8f)
                           { StartCap = LineCap.Round, EndCap = LineCap.Round })
                        g.DrawLine(handle, 15.1f, 9.5f, 21.4f, 4.2f);
                    break;
                case "background" or "remove-background" or "person" or "cutout":
                    Circle(12f, 8.4f, 3.1f);
                    Curve(p => p.AddArc(5.2f, 12.6f, 13.6f, 9.6f, 180, 180));
                    Line(5.2f, 17.4f, 5.2f, 19.6f);
                    Line(18.8f, 17.4f, 18.8f, 19.6f);
                    break;
                case "paint" or "mask" or "brush":
                    Line(13.4f, 10.6f, 19.6f, 4.4f);
                    Lines(P(10.6f, 8.2f), P(15.8f, 13.4f));
                    Curve(p =>
                    {
                        p.AddBezier(10.6f, 8.2f, 7.4f, 9.6f, 5.2f, 13.4f, 4.4f, 19.6f);
                        p.AddBezier(4.4f, 19.6f, 8.6f, 19.2f, 13.2f, 17.2f, 15.8f, 13.4f);
                    });
                    break;
                case "sliders" or "settings" or "advanced" or "tune":
                    Line(4f, 7f, 20f, 7f);
                    Line(4f, 12f, 20f, 12f);
                    Line(4f, 17f, 20f, 17f);
                    Dot(9f, 7f, 1.9f);
                    Dot(15.5f, 12f, 1.9f);
                    Dot(7.5f, 17f, 1.9f);
                    break;
                case "crop":
                    Lines(P(7f, 3.5f), P(7f, 17f), P(20.5f, 17f));
                    Lines(P(3.5f, 7f), P(17f, 7f), P(17f, 20.5f));
                    break;
                case "layers" or "batch" or "stack" or "queue":
                    Lines(P(12f, 3.8f), P(20.2f, 8.2f), P(12f, 12.6f), P(3.8f, 8.2f), P(12f, 3.8f));
                    Lines(P(4.6f, 13.2f), P(12f, 17.2f), P(19.4f, 13.2f));
                    Lines(P(4.6f, 17.4f), P(12f, 21.2f), P(19.4f, 17.4f));
                    break;
                case "model" or "cpu" or "chip":
                    Rect(7f, 7f, 10f, 10f, 2f);
                    Rect(10.4f, 10.4f, 3.2f, 3.2f, 0.8f);
                    foreach (float at in new[] { 9.5f, 14.5f })
                    {
                        Line(at, 3.8f, at, 7f);
                        Line(at, 17f, at, 20.2f);
                        Line(3.8f, at, 7f, at);
                        Line(17f, at, 20.2f, at);
                    }
                    break;
                case "logo" or "badge":
                    Circle(12f, 12f, 8.2f);
                    Sparkle(12f, 12f, 4.4f);
                    break;
                case "history" or "clock":
                    Circle(12f, 12f, 8.2f);
                    Lines(P(12f, 7.4f), P(12f, 12f), P(15.6f, 14.2f));
                    break;
                case "refresh" or "rerun":
                    Curve(p => p.AddArc(4.6f, 4.6f, 14.8f, 14.8f, -40, 290));
                    Lines(P(19.8f, 4.2f), P(19.6f, 9.4f), P(14.6f, 9f));
                    break;
                case "info" or "limits":
                    Circle(12f, 12f, 8.2f);
                    Dot(12f, 8.2f, 1.05f);
                    Line(12f, 11.4f, 12f, 16.4f);
                    break;
                case "arrow-right" or "next":
                    Line(4.5f, 12f, 19f, 12f);
                    Lines(P(13.6f, 6.4f), P(19.2f, 12f), P(13.6f, 17.6f));
                    break;
                default: // image, photo, and anything unrecognised
                    Photo();
                    break;
            }
        }
        finally { g.Restore(state); }
    }
}

/// The PanGen mark: the skillet, dark on an amber tile.  One solid
/// amber square in the header is the brand; everything under it stays
/// charcoal.  Opaque -- it fills its rectangle with its own BackColor
/// (set it to Theme.Bg, or leave it and the colour behind it is used)
/// and centres a square tile in whatever bounds it is given.
public sealed class PanMark : Control
{
    public PanMark()
    {
        BackColor = Theme.Bg;
        SetStyle(PanPaint.Painted, true);
        DoubleBuffered = true;
        TabStop = false;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        PanPaint.FillExact(g, ClientRectangle,
            BackColor.A > 0 ? BackColor : PanPaint.Backdrop(this));
        int side = Math.Min(Width, Height);
        if (side <= 0) return;
        var tile = new Rectangle((Width - side) / 2, (Height - side) / 2, side, side);
        PanPaint.Surface(g, tile, side * 0.26f, PanPaint.Primary, PanPaint.PrimaryLine,
            Math.Max(1f, PanPaint.Scale(this, 1f)));
        int inset = (int)Math.Round(side * 0.17f);
        PanIcons.Draw(g, "skillet",
            new Rectangle(tile.X + inset, tile.Y + inset, side - inset * 2, side - inset * 2),
            E1.OnAccent, Math.Max(1.4f, side * 0.046f));
    }
}

/// A note that looks like one: a soft amber panel with an amber edge
/// and a strip down its left, or the same shape in red when something
/// is wrong.  It is a Label and behaves like the responsive ones --
/// its height is Ui.MeasureHeight over its own Padding, and the text
/// is painted into exactly that padding, so Ui.LogicalPadding plus
/// the usual measurement can never clip a line.
public sealed class PanNote : Label
{
    private bool _fitting;
    private NativeNoteKind _kind = NativeNoteKind.Info;
    /// Info is amber, Neutral is plain (the next step, not a
    /// failure), Error is red only for a real problem.
    public NativeNoteKind Kind
    {
        get => _kind;
        set
        {
            if (_kind == value) return;
            _kind = value;
            BackColor = value switch
            {
                NativeNoteKind.Error => Color.FromArgb(62, 34, 30),
                NativeNoteKind.Neutral => Theme.Surface,
                _ => Color.FromArgb(48, 37, 25),
            };
            ForeColor = value switch
            {
                NativeNoteKind.Error => Color.FromArgb(252, 208, 208),
                NativeNoteKind.Neutral => Theme.Text,
                _ => Color.FromArgb(245, 220, 190),
            };
            Invalidate();
        }
    }
    public bool Error
    {
        get => _kind == NativeNoteKind.Error;
        set => Kind = value ? NativeNoteKind.Error : NativeNoteKind.Info;
    }

    public PanNote()
    {
        UseMnemonic = false;
        AutoSize = false;
        Font = Theme.Font(9.5f);
        BackColor = Color.FromArgb(48, 37, 25);
        ForeColor = Color.FromArgb(245, 220, 190);
        TextAlign = ContentAlignment.TopLeft;
        Padding = new Padding(14, 10, 14, 10);
        SetStyle(PanPaint.Painted, true);
        DoubleBuffered = true;
    }

    // The ResponsiveLabel rule (UiLayout.cs), kept here because this
    // label paints itself: measured height whenever anything that can
    // change it does, docked-fill and autosize left to WinForms.
    public void FitHeight()
    {
        if (_fitting || AutoSize || Dock == DockStyle.Fill || Width <= 0) return;
        _fitting = true;
        try { Height = Ui.MeasureHeight(this, Text, Width); }
        finally { _fitting = false; }
    }

    protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); FitHeight(); Invalidate(); }
    protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); FitHeight(); }
    protected override void OnPaddingChanged(EventArgs e) { base.OnPaddingChanged(e); FitHeight(); }
    protected override void OnResize(EventArgs e) { base.OnResize(e); FitHeight(); }
    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        FitHeight();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        PanPaint.FillBackdrop(g, this);
        float radius = PanPaint.Scale(this, 12f);
        PanPaint.Surface(g, ClientRectangle, radius, BackColor,
            _kind == NativeNoteKind.Error ? Color.FromArgb(140, 80, 68)
                : _kind == NativeNoteKind.Neutral ? Theme.Line : Color.FromArgb(110, 80, 45),
            Math.Max(1f, PanPaint.Scale(this, 1f)));
        // The left strip, clipped to the rounded panel and only when
        // the caller's padding really leaves room for it.
        if (Padding.Left >= PanPaint.Px(this, 9))
        {
            var clip = g.Clip;
            using (var path = PanPaint.Path(ClientRectangle, radius))
            {
                g.SetClip(path);
                using var strip = new SolidBrush(_kind == NativeNoteKind.Error ? NativeUi.Bad
                    : _kind == NativeNoteKind.Neutral ? Theme.Muted : Theme.Accent);
                g.FillRectangle(strip, 0, 0, Math.Max(2, PanPaint.Px(this, 3)), Height);
            }
            g.Clip = clip;
        }
        TextRenderer.DrawText(g, Text, Font,
            new Rectangle(Padding.Left, Padding.Top,
                Math.Max(1, Width - Padding.Horizontal),
                Math.Max(1, Height - Padding.Vertical)),
            Enabled ? ForeColor : PanPaint.DisabledText,
            TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | PanPaint.Align(TextAlign));
    }
}

/// A combo box with no white left in it.  Owner-drawn rows give the
/// closed field and the dropdown the field colour, the amber tint
/// for the highlighted row and readable disabled text; the arrow and
/// border, which WinForms otherwise leaves to the system theme, are
/// painted over the native control after each WM_PAINT.  Everything
/// else stays native -- keyboard, type-ahead, dropdown placement,
/// Ui.WireCombo's widest-item width -- because a fake dropdown is how
/// a settings screen gets worse, not prettier.
internal sealed class PanComboBox : ComboBox
{
    private bool _hover;

    internal PanComboBox()
    {
        DropDownStyle = ComboBoxStyle.DropDownList;
        FlatStyle = FlatStyle.Flat;
        DrawMode = DrawMode.OwnerDrawFixed;
        BackColor = Theme.Surface;
        ForeColor = Theme.Text;
        Font = Theme.Font(10f);
        Cursor = Cursors.Hand;
        MaxDropDownItems = 12;
        Theme.DarkScrollbars(this);
    }

    // No native frame at all: the system border showed as pale edges
    // round a dark field on real Windows, whatever FlatStyle said.
    // PaintChrome below draws the whole closed box.
    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.Style &= ~0x00800000;    // WS_BORDER
            cp.ExStyle &= ~0x00000200;  // WS_EX_CLIENTEDGE
            return cp;
        }
    }

    // Row height from the real font on the real monitor, never the
    // 96-DPI number WinForms starts with.  A line plus 10 logical px
    // is a comfortable row and lands the closed box inside the
    // Ui.FieldHeight the layout reserved for it.
    private void SizeItems()
    {
        int height = E1.Unit(this) != null ? Ui.Px(this, 32) : Ui.LineHeight(this) + Ui.Px(this, 10);
        if (ItemHeight != height) ItemHeight = height;
    }

    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); SizeItems(); }
    protected override void OnFontChanged(EventArgs e)
    {
        base.OnFontChanged(e);
        if (IsHandleCreated) SizeItems();
    }
    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        SizeItems();
        Invalidate();
    }
    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; Invalidate(); }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
    protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); _hover = false; Invalidate(); }

    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        var g = e.Graphics;
        bool closed = (e.State & DrawItemState.ComboBoxEdit) != 0;
        bool picked = !closed && (e.State & DrawItemState.Selected) != 0;
        using (var fill = new SolidBrush(closed ? Theme.Surface : picked ? Theme.AccentSoft : E1.MenuBg))
            g.FillRectangle(fill, e.Bounds);
        if (e.Index < 0 || e.Index >= Items.Count) return;
        int inset = PanPaint.Px(this, 10);
        TextRenderer.DrawText(g, GetItemText(Items[e.Index]) ?? "", Font,
            new Rectangle(e.Bounds.X + inset, e.Bounds.Y,
                Math.Max(1, e.Bounds.Width - inset - PanPaint.Px(this, 4)), e.Bounds.Height),
            !Enabled ? PanPaint.DisabledText : closed || picked ? Theme.Text : PanPaint.SoftText,
            TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix
                | TextFormatFlags.VerticalCenter);
    }

    protected override void WndProc(ref Message m)
    {
        // WM_NCCALCSIZE: no non-client area at all.  Dropping WS_BORDER
        // was not enough on real Windows -- the themed combo kept a
        // pale 1px frame outside the client rectangle PaintChrome can
        // reach, so the box looked square and cut at its top edge
        // (2026-12-17).  Client = the whole control, and PaintChrome
        // draws every pixel of it.  The dropdown list is its own
        // window and keeps its own frame.
        if (m.Msg == 0x0083) { m.Result = IntPtr.Zero; return; }
        base.WndProc(ref m);
        // WM_PAINT: the native control has just drawn the field and
        // its own light arrow button; ours goes over the top.
        if (m.Msg == 0x000F && IsHandleCreated && Width > 0 && Height > 0) PaintChrome();
    }

    private void PaintChrome()
    {
        using var g = Graphics.FromHwnd(Handle);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        // The whole closed box, not just the arrow, and the colour
        // behind it first so the rounded corners are real.  The
        // chevron sits at the mockup's inset (centre 42 design px in
        // from the edge), never flush with it: the native scrollbar
        // width put it half outside the field on real Windows.
        PanPaint.FillBackdrop(g, this);
        PanPaint.Surface(g, ClientRectangle, PanPaint.Scale(this, 6f), Theme.Surface,
            !Enabled ? PanPaint.DisabledLine
            : Focused || DroppedDown ? Theme.Accent
            : _hover ? PanPaint.HoverLine : Theme.Line,
            Math.Max(1f, PanPaint.Scale(this, 1f)));
        int inset = PanPaint.Px(this, 12);
        int chevron = Width - PanPaint.Px(this, 21);
        TextRenderer.DrawText(g,
            SelectedIndex >= 0 ? GetItemText(Items[SelectedIndex]) ?? "" : Text, Font,
            new Rectangle(inset, 0, Math.Max(1, chevron - PanPaint.Px(this, 10) - inset), Height),
            Enabled ? Theme.Text : PanPaint.DisabledText,
            TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix
                | TextFormatFlags.VerticalCenter);
        float cy = Height / 2f;
        float w = PanPaint.Scale(this, 5.5f), h = PanPaint.Scale(this, 3f);
        using var pen = new Pen(Enabled ? Theme.Muted : PanPaint.DisabledText,
                   Math.Max(1.2f, PanPaint.Scale(this, 2f)))
               { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        g.DrawLines(pen, new[]
        {
            new PointF(chevron - w, cy - h), new PointF(chevron, cy + h),
            new PointF(chevron + w, cy - h),
        });
    }
}

/// Real percent when the backend has one; a moving stripe (no number)
/// when the job has no sampler steps to count.  One slim solid bar --
/// amber while it works, green when it is done.  The old amber-to-
/// sky gradient said nothing the number beside it did not.
public sealed class NativeProgressBar : Control
{
    private double? _percent;
    private bool _indeterminate;
    private bool _done;
    private bool _failed;
    private int _phase;
    private readonly System.Windows.Forms.Timer _timer;

    public NativeProgressBar()
    {
        Height = 12;
        DoubleBuffered = true;
        SetStyle(ControlStyles.ResizeRedraw | ControlStyles.AllPaintingInWmPaint
            | ControlStyles.OptimizedDoubleBuffer, true);
        TabStop = false;
        _timer = new System.Windows.Forms.Timer { Interval = 250 };
        _timer.Tick += (_, _) =>
        {
            // 4 Hz instead of ~17 (2.2.4): the stripe steps four
            // times further per tick, so it travels at the same
            // speed -- only the repaint rate changed.
            _phase = (_phase + Math.Max(2, Ui.Px(this, 25))) % Math.Max(1, Width);
            Invalidate();
        };
    }

    public void Set(double? percent, bool indeterminate, bool done = false,
        bool failed = false)
    {
        double? next = percent == null ? null : Math.Clamp(percent.Value, 0, 100);
        // A done or failed bar can never spin, even if a caller hands
        // it a stale running snapshot.
        bool spin = indeterminate && !done && !failed;
        if (next == _percent && spin == _indeterminate && done == _done
            && failed == _failed) return;
        _percent = next;
        _indeterminate = spin;
        _done = done;
        _failed = failed;
        if (_indeterminate && Visible) _timer.Start(); else _timer.Stop();
        Invalidate();   // this bar only; the 250ms timer does the same
    }

    /// Stop the stripe where it stands, keeping any real percent.
    /// For endings with no final snapshot to render (a download the
    /// backend no longer knows, say).
    public void Freeze(bool failed = false)
    {
        _indeterminate = false;
        _failed = _failed || failed;
        _timer.Stop();
        Invalidate();
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (_indeterminate && Visible) _timer.Start(); else _timer.Stop();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        PanPaint.FillBackdrop(g, this);
        // Slimmer than the room layout gives it, centred in it, so the
        // bar breathes instead of filling its slot edge to edge.
        int thickness = Math.Min(Height, Math.Max(Ui.Px(this, 4), Ui.Px(this, 8)));
        var track = new Rectangle(0, (Height - thickness) / 2, Width, thickness);
        PanPaint.Surface(g, track, thickness / 2f, Theme.Surface2);
        using var fill = new SolidBrush(_failed ? NativeUi.Bad : _done ? NativeUi.Good : Theme.Accent);
        var clip = g.Clip;
        using (var path = PanPaint.Path(track, thickness / 2f))
        {
            g.SetClip(path);
            if (_indeterminate)
            {
                int stripe = Math.Max(Ui.Px(this, 48), Width * 28 / 100);
                for (int x = _phase - Width; x < Width; x += Width)
                    PanPaint.Surface(g, new Rectangle(x, track.Y, stripe, thickness),
                        thickness / 2f, _done ? NativeUi.Good : Theme.Accent);
            }
            else if (_percent is { } p and > 0)
            {
                int w = Math.Clamp((int)Math.Round(Width * p / 100.0), thickness, Width);
                g.FillRectangle(fill, 0, track.Y, w, thickness);
            }
        }
        g.Clip = clip;
    }

    internal static GraphicsPath Rounded(int x, int y, int w, int h, int r) =>
        PanPaint.Path(new RectangleF(x, y, w, h), r);

    protected override void Dispose(bool disposing)
    {
        if (disposing) _timer.Dispose();
        base.Dispose(disposing);
    }
}

public static class NativeGraphics
{
    public static void FillRoundedRectangle(this Graphics g, Brush brush, int x, int y, int w, int h, int r)
    {
        using var path = NativeProgressBar.Rounded(x, y, w, h, r);
        g.FillPath(brush, path);
    }
    public static void DrawRoundedRectangle(this Graphics g, Pen pen, int x, int y, int w, int h, int r)
    {
        using var path = NativeProgressBar.Rounded(x, y, w, h, r);
        g.DrawPath(pen, path);
    }
}

/// A card: one step off the window, one line, rounded corners, and
/// the colour behind it in the corners so the rounding is real.  Its
/// children are docked inside its padding and paint after it, exactly
/// as before; only the rectangle they used to sit on is gone.
public sealed class NativeCard : Panel
{
    /// The finished file's real size, so the picture box can be
    /// aspect-aware instead of one fixed height for every frame.
    public (int W, int H)? ImageSize { get; set; }

    /// Every name this result is known by (NativeHistoryRestore.
    /// IdentityKeys), so a result arriving again -- a resumed job
    /// handing back a file launch already restored -- replaces its
    /// card instead of doubling it, and Delete finds this card and
    /// not a same-named one.
    public string[] Identity { get; set; } = Array.Empty<string>();

    /// Restored from History at launch rather than made this
    /// session, so the Earlier results heading can go when the
    /// last of them is trimmed or deleted.
    public bool Restored { get; set; }
    public string TitleText = "";
    public string DisplayTitle = "";
    public string MetaText = "";
    public string FileName = "";
    public string Kind = "";
    public bool IsNew;
    public bool Favorite;
    public System.Text.Json.Nodes.JsonObject? Result;
    public object? Before;
    public System.Collections.Generic.List<(string Text, System.Func<System.Threading.Tasks.Task> Work, bool Danger)> Actions = new();
    public NativeImagePreview? Picture;

    public NativeCard()
    {
        BackColor = Theme.Panel;
        DoubleBuffered = true;
        SetStyle(ControlStyles.ResizeRedraw | ControlStyles.AllPaintingInWmPaint
            | ControlStyles.OptimizedDoubleBuffer, true);
        Padding = new Padding(16);
        WireHover(this);
    }

    private bool _hover;
    /// The pointer is somewhere on this tile -- picture, letterbox,
    /// title, a button, or the card between them.
    internal bool Hovered => _hover;

    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Point p);
    [DllImport("user32.dll")] private static extern IntPtr GetParent(IntPtr h);

    /// WinForms mouse events belong to the topmost child, and the
    /// card is told the pointer LEFT it the moment it crosses onto
    /// the picture (real Windows, 2026-12-17: only the bottom half
    /// of a tile ever lit up, because the picture is a child control
    /// covering the top).  So the card listens to itself and every
    /// descendant, present or added later, and each event asks
    /// Windows which window is really under the pointer: this card
    /// or a descendant means hovered, anything else -- the gap
    /// between tiles, the tile menu over the card, another window --
    /// means not.  Crossing child to child never changes the answer,
    /// so there is no flicker, and leaving through an overlapping
    /// menu cannot strand a ghost highlight the way a plain
    /// bounds-contains-the-cursor check would.
    private void WireHover(Control c)
    {
        c.MouseEnter += (_, _) => RefreshHover();
        c.MouseLeave += (_, _) => RefreshHover();
        c.MouseMove += (_, _) => QueueHoverRefresh();
        c.ControlAdded += (_, e) => { if (e.Control != null) WireHover(e.Control); };
        foreach (Control child in c.Controls) WireHover(child);
    }

    private bool _hoverQueued;

    /// Pointer motion over a big tile arrives in bursts (dozens
    /// of events per sweep), and every one used to re-run the
    /// window-under-pointer walk.  Motion now coalesces (2.2.4):
    /// at most one re-check is ever queued, and it reads the
    /// pointer's position when it runs, so the hover answer --
    /// and every pixel it paints -- is exactly the one the
    /// direct call would have produced, just not recomputed per
    /// event.  Enter and leave still answer immediately.
    private void QueueHoverRefresh()
    {
        if (_hoverQueued || IsDisposed) return;
        if (!IsHandleCreated) { RefreshHover(); return; }
        _hoverQueued = true;
        try
        {
            BeginInvoke(new Action(() =>
            {
                _hoverQueued = false;
                if (!IsDisposed) RefreshHover();
            }));
        }
        catch (InvalidOperationException)
        {
            _hoverQueued = false;
            RefreshHover();
        }
    }

    private void RefreshHover()
    {
        bool inside = false;
        if (IsHandleCreated && ClientRectangle.Contains(PointToClient(Cursor.Position)))
            for (IntPtr h = WindowFromPoint(Cursor.Position); h != IntPtr.Zero; h = GetParent(h))
                if (h == Handle) { inside = true; break; }
        if (_hover == inside) return;
        _hover = inside;
        // The tile's visible parts too (they are its direct
        // children): the letterbox, labels and button corners follow
        // the card.  Named one by one, never a recursive invalidate
        // -- that erased result pictures once per progress poll
        // (2026-12-14) and stays banned.  Paint only, once per real
        // hover change: no bounds, no layout.
        Invalidate();
        foreach (Control child in Controls)
            if (child.Visible) child.Invalidate();
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        PanPaint.FillBackdrop(g, this);
        // Colour only: lifting the card paint moved it behind its
        // static children and clipped its top border (2026-12-17).
        // H1 hover, the whole tile in exactly these bounds: surface
        // one step lighter (#26211D -> #2E2822) and the amber border
        // all the way round, picture half included, at the NEW
        // border's width.  Unhovered is the resting tile, unchanged.
        PanPaint.Surface(g, ClientRectangle, PanPaint.Scale(this, 9f),
            _hover ? Theme.Surface2 : Theme.Surface,
            IsNew || _hover ? Theme.Accent : Theme.Line,
            Math.Max(1f, PanPaint.Scale(this, IsNew || _hover ? 1.5f : 1f)));
        if (IsNew)
        {
            using var f = E1.Unit(this) is { } u ? Theme.FontPx((float)(13 * u), bold: true) : Theme.Font(8.5f, bold: true);
            var r = new Rectangle(PanPaint.Px(this,18), PanPaint.Px(this,18), PanPaint.Px(this,58), PanPaint.Px(this,26));
            PanPaint.Surface(g, r, PanPaint.Scale(this, 5f), PanPaint.Primary, null);
            TextRenderer.DrawText(g, "NEW", f, r, E1.OnAccent, TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.NoPrefix);
        }
        if (Favorite)
        {
            using var f = Theme.Font(13f, bold: true);
            TextRenderer.DrawText(g, "★", f, new Rectangle(Width-PanPaint.Px(this,34), PanPaint.Px(this,4), PanPaint.Px(this,30), PanPaint.Px(this,28)),
                Theme.Accent, TextFormatFlags.HorizontalCenter|TextFormatFlags.NoPrefix);
        }
    }
}

/// The prompt's rounded home.  The TextBox inside stays a real
/// TextBox (caret, selection, IME, undo) with no border of its own;
/// this host paints the inset field, the rounded edge and a quiet
/// amber edge while it has focus, and gives the text real padding
/// instead of the native box's text hard against a square frame --
/// the one square control left in a rounded window, and the one
/// panhead2016 looks at most.
public sealed class PanPromptHost : Panel
{
    private readonly TextBox _box;
    private bool _dragging;
    private int _dragOffset;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);

    public PanPromptHost(TextBox box)
    {
        _box = box;
        _box.BorderStyle = BorderStyle.None;
        _box.BackColor = NativeUi.Field;
        // No native scrollbar: it was a black bar in a cast-iron field
        // on real Windows.  The host draws the same thin thumb as the
        // panels, and the box still scrolls itself by caret and wheel.
        _box.ScrollBars = ScrollBars.None;
        DoubleBuffered = true;
        BackColor = Theme.Bg;
        SetStyle(ControlStyles.ResizeRedraw | ControlStyles.AllPaintingInWmPaint
            | ControlStyles.OptimizedDoubleBuffer, true);
        Controls.Add(_box);
        _box.GotFocus += (_, _) => Invalidate();
        _box.LostFocus += (_, _) => Invalidate();
        _box.TextChanged += (_, _) => Invalidate();
        _box.KeyUp += (_, _) => Invalidate();
        _box.MouseUp += (_, _) => Invalidate();
        _box.MouseWheel += (_, _) => { if (IsHandleCreated) BeginInvoke(Invalidate); };
        Click += (_, _) => _box.Focus();
    }

    private int LineCount => _box.IsHandleCreated
        ? (int)SendMessage(_box.Handle, 0x00BA, IntPtr.Zero, IntPtr.Zero)   // EM_GETLINECOUNT
        : 1;
    private int FirstLine => _box.IsHandleCreated
        ? (int)SendMessage(_box.Handle, 0x00CE, IntPtr.Zero, IntPtr.Zero)   // EM_GETFIRSTVISIBLELINE
        : 0;
    private int VisibleLines => Math.Max(1, _box.Height / Math.Max(1, Ui.LineHeight(_box)));
    private bool BarShown => LineCount > VisibleLines;

    private Rectangle Thumb()
    {
        int track = Height - Ui.Px(this, 12);
        int lines = Math.Max(1, LineCount);
        int h = Math.Clamp(track * VisibleLines / lines, Ui.Px(this, 20), track);
        int range = Math.Max(1, lines - VisibleLines);
        int y = Ui.Px(this, 6) + (track - h) * Math.Clamp(FirstLine, 0, range) / range;
        return new Rectangle(Width - Ui.Px(this, 8), y, Ui.Px(this, 4), h);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (BarShown && e.Button == MouseButtons.Left && e.X >= Width - Ui.Px(this, 14))
        {
            var thumb = Thumb();
            if (e.Y >= thumb.Y && e.Y <= thumb.Bottom)
            { _dragging = true; _dragOffset = e.Y - thumb.Y; Capture = true; }
            else LineScroll((e.Y < thumb.Y ? -1 : 1) * VisibleLines);
            return;
        }
        base.OnMouseDown(e);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_dragging)
        {
            int track = Height - Ui.Px(this, 12), h = Thumb().Height;
            int range = Math.Max(1, LineCount - VisibleLines);
            int want = track <= h ? 0
                : (e.Y - _dragOffset - Ui.Px(this, 6)) * range / (track - h);
            LineScroll(Math.Clamp(want, 0, range) - FirstLine);
            return;
        }
        base.OnMouseMove(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (_dragging) { _dragging = false; Capture = false; return; }
        base.OnMouseUp(e);
    }

    private void LineScroll(int lines)
    {
        if (lines != 0 && _box.IsHandleCreated)
            SendMessage(_box.Handle, 0x00B6, IntPtr.Zero, (IntPtr)lines);   // EM_LINESCROLL
        Invalidate();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        int left = Ui.Px(this, 13), right = Ui.Px(this, 12), top = Ui.Px(this, 10);
        _box.SetBounds(left, top, Math.Max(1, Width - left - right),
            Math.Max(1, Height - top * 2));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        PanPaint.FillBackdrop(g, this);
        PanPaint.Surface(g, ClientRectangle, PanPaint.Scale(this, 7f),
            NativeUi.Field,
            _box.Focused ? PanPaint.AccentLine : Theme.Line,
            Math.Max(1f, PanPaint.Scale(this, _box.Focused ? 1.5f : 1f)));
        if (BarShown)
        {
            var thumb = Thumb();
            PanPaint.Surface(g, thumb, thumb.Width / 2f,
                _dragging ? Theme.AccentText : E1.Scroll, null);
        }
    }
}
