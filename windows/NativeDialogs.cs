using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace LocalGenerator;

// Paint-area editor, before/after compare, and the honest-limits text.
// All custom-drawn native controls; nothing here talks to the backend.

/// Paint the area to change.  The mask is white on transparent at most
/// 4096px on a side (the server sizes it to the photo), shown as a red
/// tint.  Export, in the main form, is white on black, white = edit --
/// the exact polarity prepare_mask expects.
public sealed class NativeMaskDialog : Form
{
    public Bitmap? Mask { get; private set; }
    public int Feather { get; private set; }

    private readonly Bitmap _image;
    private readonly bool _imageTransparent;
    private readonly Bitmap _mask;
    private readonly List<byte[]> _undo = new();
    private readonly MaskCanvas _canvas;
    private readonly Label _state;
    private string _tool = "brush";
    private readonly TrackBar _brush;
    private readonly TrackBar _feather;
    private readonly Label _brushValue;
    private readonly Label _featherValue;

    public NativeMaskDialog(Bitmap image, Bitmap? existingMask, int feather)
    {
        _image = image;
        _imageTransparent = NativeImages.HasTransparency(image);
        Feather = feather;
        var scale = Math.Min(1.0, 4096.0 / Math.Max(image.Width, image.Height));
        int w = Math.Max(1, (int)Math.Round(image.Width * scale));
        int h = Math.Max(1, (int)Math.Round(image.Height * scale));
        _mask = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        if (existingMask != null)
            using (var g = Graphics.FromImage(_mask))
                g.DrawImage(existingMask, 0, 0, w, h);

        NativeUi.StyleDialog(this, "Paint the area to change", 980, 760);
        var note = NativeUi.Text(
            "One image at a time — a painted area does not transfer to a batch. FLUX.1 Fill regenerates only the red area (grown a little, feathered) and your original is composited back exactly outside it. In the prompt, describe what should be in the painted area — \"empty wooden dock boards, calm lake behind\", not \"remove the person\". Klein cannot do a painted mask, so this needs a FLUX.1 Fill model.", 9.5f, muted: true);
        note.Dock = DockStyle.Top;
        Ui.LogicalPadding(note, new Padding(16, 10, 16, 0));
        note.TextAlign = ContentAlignment.TopLeft;

        _brush = new TrackBar { Minimum = 5, Maximum = 220, Value = 48, Width = 170, TickStyle = TickStyle.None, BackColor = Theme.Bg };
        _feather = new TrackBar { Minimum = 0, Maximum = 16, Value = Math.Clamp(feather, 0, 16), Width = 120, TickStyle = TickStyle.None, BackColor = Theme.Bg };
        _brushValue = NativeUi.Text("Brush 48px", 9.5f, muted: true);
        _featherValue = NativeUi.Text($"Feather {_feather.Value}px", 9.5f, muted: true);
        _brush.ValueChanged += (_, _) => _brushValue.Text = $"Brush {_brush.Value}px";
        _feather.ValueChanged += (_, _) => _featherValue.Text = $"Feather {_feather.Value}px";

        var tools = NativeUi.Row(DockStyle.Top, new Padding(16, 6, 16, 6));
        var chips = new List<NativeChip>();
        foreach (var (key, text) in new[] { ("brush", "Brush"), ("ellipse", "Ellipse"), ("eraser", "Eraser") })
        {
            var chip = new NativeChip(key, text, quiet: true) { Active = key == _tool };
            chip.Click += (_, _) =>
            {
                _tool = chip.Key;
                foreach (var c in chips) c.Active = c.Key == _tool;
            };
            chips.Add(chip); tools.Controls.Add(chip);
        }
        tools.Controls.AddRange(new Control[] { _brushValue, _brush, _featherValue, _feather });

        _canvas = new MaskCanvas(this) { Dock = DockStyle.Fill };
        _state = NativeUi.Text("", 9.5f, muted: true);

        var bottom = NativeUi.Row(DockStyle.Bottom, new Padding(16, 8, 16, 12));
        var undo = NativeUi.Button("Undo");
        undo.Click += (_, _) => Undo();
        var invert = NativeUi.Button("Invert");
        invert.Click += (_, _) => { PushUndo(); Invert(); Changed(); };
        var clear = NativeUi.Button("Clear mask");
        clear.Click += (_, _) =>
        {
            PushUndo();
            using var g = Graphics.FromImage(_mask);
            g.Clear(Color.Transparent);
            Changed();
        };
        var done = NativeUi.Button("Use this mask", primary: true);
        done.Click += (_, _) =>
        {
            Feather = _feather.Value;
            Mask = HasPixels() ? (Bitmap)_mask.Clone() : null;
            DialogResult = DialogResult.OK;
            Close();
        };
        var cancel = NativeUi.Button("Cancel");
        cancel.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };
        bottom.Controls.AddRange(new Control[] { undo, invert, clear, _state, done, cancel });

        Controls.Add(_canvas);
        Controls.Add(bottom);
        Controls.Add(tools);
        Controls.Add(note);
        Changed();
    }

    internal Bitmap ImageBitmap => _image;
    internal bool ImageTransparent => _imageTransparent;
    internal Bitmap MaskBitmap => _mask;
    internal string Tool => _tool;
    internal int BrushPixels => _brush.Value;

    internal void PushUndo()
    {
        _undo.Add(NativeImages.PngBytes(_mask));
        if (_undo.Count > 20) _undo.RemoveAt(0);
    }

    private void Undo()
    {
        if (_undo.Count == 0) return;
        var bytes = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        using var stream = new MemoryStream(bytes);
        using var saved = new Bitmap(stream);
        using var g = Graphics.FromImage(_mask);
        g.CompositingMode = CompositingMode.SourceCopy;
        g.Clear(Color.Transparent);
        g.DrawImage(saved, 0, 0, _mask.Width, _mask.Height);
        Changed();
    }

    private void Invert()
    {
        var data = _mask.LockBits(new Rectangle(0, 0, _mask.Width, _mask.Height),
            ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
        try
        {
            var bytes = new byte[Math.Abs(data.Stride) * _mask.Height];
            Marshal.Copy(data.Scan0, bytes, 0, bytes.Length);
            for (int y = 0; y < _mask.Height; y++)
                for (int x = 0; x < _mask.Width; x++)
                {
                    int i = y * Math.Abs(data.Stride) + x * 4;
                    bool painted = bytes[i + 3] > 0;
                    bytes[i] = bytes[i + 1] = bytes[i + 2] = painted ? (byte)0 : (byte)255;
                    bytes[i + 3] = painted ? (byte)0 : (byte)255;
                }
            Marshal.Copy(bytes, 0, data.Scan0, bytes.Length);
        }
        finally { _mask.UnlockBits(data); }
    }

    internal bool HasPixels()
    {
        var data = _mask.LockBits(new Rectangle(0, 0, _mask.Width, _mask.Height),
            ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            var bytes = new byte[Math.Abs(data.Stride) * _mask.Height];
            Marshal.Copy(data.Scan0, bytes, 0, bytes.Length);
            for (int y = 0; y < _mask.Height; y++)
                for (int x = 0; x < _mask.Width; x++)
                    if (bytes[y * Math.Abs(data.Stride) + x * 4 + 3] > 0) return true;
            return false;
        }
        finally { _mask.UnlockBits(data); }
    }

    internal void Changed()
    {
        _state.Text = HasPixels()
            ? "  Area painted — describe what should be in it   "
            : "  Nothing painted yet   ";
        _canvas.Invalidate();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _mask.Dispose();
        base.Dispose(disposing);
    }

    private sealed class MaskCanvas : Control
    {
        private readonly NativeMaskDialog _owner;
        private PointF? _start;
        private PointF _last;
        private RectangleF? _preview;

        public MaskCanvas(NativeMaskDialog owner)
        {
            _owner = owner;
            DoubleBuffered = true;
            BackColor = NativeUi.Field;
            SetStyle(ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.Cross;
        }

        private RectangleF Fit()
        {
            var image = _owner.ImageBitmap;
            var scale = Math.Min((Width - 24.0) / image.Width, (Height - 24.0) / image.Height);
            float w = (float)(image.Width * scale), h = (float)(image.Height * scale);
            return new RectangleF((Width - w) / 2, (Height - h) / 2, w, h);
        }

        private PointF ToMask(Point p)
        {
            var fit = Fit();
            var mask = _owner.MaskBitmap;
            return new PointF((p.X - fit.X) * mask.Width / fit.Width,
                              (p.Y - fit.Y) * mask.Height / fit.Height);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            var fit = Fit();
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            if (_owner.ImageTransparent)
                NativeImages.DrawCheckerboard(g, Rectangle.Round(fit), Ui.Px(this, 16));
            g.DrawImage(_owner.ImageBitmap, fit);
            // White paint -> translucent red, by diagonal colour matrix.
            var matrix = new ColorMatrix(new[]
            {
                new[] { 239f / 255, 0, 0, 0, 0 },
                new[] { 0, 68f / 255, 0, 0, 0 },
                new[] { 0, 0, 68f / 255, 0, 0 },
                new[] { 0, 0, 0, 0.58f, 0 },
                new float[] { 0, 0, 0, 0, 1 },
            });
            using var attributes = new ImageAttributes();
            attributes.SetColorMatrix(matrix);
            g.DrawImage(_owner.MaskBitmap,
                Rectangle.Round(fit), 0, 0, _owner.MaskBitmap.Width, _owner.MaskBitmap.Height,
                GraphicsUnit.Pixel, attributes);
            if (_preview is { } preview)
            {
                var mask = _owner.MaskBitmap;
                var rect = new RectangleF(
                    fit.X + preview.X * fit.Width / mask.Width,
                    fit.Y + preview.Y * fit.Height / mask.Height,
                    preview.Width * fit.Width / mask.Width,
                    preview.Height * fit.Height / mask.Height);
                using var brush = new SolidBrush(Color.FromArgb(148, 239, 68, 68));
                g.FillEllipse(brush, rect);
            }
        }

        private void PaintLine(PointF a, PointF b)
        {
            using var g = Graphics.FromImage(_owner.MaskBitmap);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            bool eraser = _owner.Tool == "eraser";
            if (eraser) g.CompositingMode = CompositingMode.SourceCopy;
            var width = Math.Max(1f, _owner.BrushPixels * _owner.MaskBitmap.Width / Fit().Width);
            using var pen = new Pen(eraser ? Color.Transparent : Color.White, width)
            {
                StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round,
            };
            g.DrawLine(pen, a, a == b ? new PointF(b.X + 0.01f, b.Y) : b);
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            Focus();
            _owner.PushUndo();
            _start = _last = ToMask(e.Location);
            if (_owner.Tool != "ellipse") PaintLine(_last, _last);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (_start == null) return;
            var p = ToMask(e.Location);
            if (_owner.Tool == "ellipse")
            {
                _preview = RectangleF.FromLTRB(
                    Math.Min(_start.Value.X, p.X), Math.Min(_start.Value.Y, p.Y),
                    Math.Max(_start.Value.X, p.X), Math.Max(_start.Value.Y, p.Y));
                Invalidate();
            }
            else { PaintLine(_last, p); _last = p; }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (_start == null) return;
            if (_owner.Tool == "ellipse" && _preview is { Width: > 4, Height: > 4 } rect)
            {
                using var g = Graphics.FromImage(_owner.MaskBitmap);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.FillEllipse(Brushes.White, rect);
            }
            _start = null; _preview = null;
            _owner.Changed();
        }
    }
}

/// Before/after slider with zoom.  Extend places the before photo at its
/// exact final-frame rectangle (source_placement from the server), so the
/// divider crosses the real seam, not a stretched guess.  Drag moves the
/// divider; zoomed in, dragging away from the divider pans.  Wheel and
/// double-click zoom.
public sealed class NativeCompareDialog : Form
{
    public NativeCompareDialog(string title, Bitmap before, Bitmap after,
        Rectangle? placement, Size finalSize, bool beforeTransparent, bool afterTransparent)
    {
        NativeUi.StyleDialog(this, "Before / after — " + title, 1040, 780);
        var canvas = new CompareCanvas(before, after, placement, finalSize,
            beforeTransparent, afterTransparent)
        { Dock = DockStyle.Fill };
        var slider = new TrackBar
        {
            Minimum = 0, Maximum = 1000, Value = 500, Width = 360, TickStyle = TickStyle.None,
            BackColor = Theme.Bg,
        };
        var zoomLabel = NativeUi.Text("Fit", 9.5f, muted: true);
        canvas.Changed += () =>
        {
            slider.Value = Math.Clamp((int)Math.Round(canvas.Split * 1000), 0, 1000);
            zoomLabel.Text = canvas.ZoomText;
        };
        slider.ValueChanged += (_, _) => canvas.SetSplit(slider.Value / 1000.0);
        var bottom = NativeUi.Row(DockStyle.Bottom, new Padding(16, 8, 16, 12));
        var zoomOut = NativeUi.Button("−");
        zoomOut.Click += (_, _) => canvas.SetZoom(canvas.Zoom / 1.5, null);
        var zoomIn = NativeUi.Button("+");
        zoomIn.Click += (_, _) => canvas.SetZoom(canvas.Zoom * 1.5, null);
        var fit = NativeUi.Button("Fit");
        fit.Click += (_, _) => canvas.SetZoom(1, null);
        var native = NativeUi.Button("100%");
        native.Click += (_, _) => canvas.SetZoom(canvas.NativeZoom, null);
        var reset = NativeUi.Button("Reset");
        reset.Click += (_, _) => { canvas.SetSplit(0.5); canvas.SetZoom(1, null); };
        var hint = NativeUi.Text(
            "  Drag to compare · wheel, double-click or + to zoom, then drag to pan · judge seams and faces at zoom",
            9f, muted: true);
        bottom.Controls.AddRange(new Control[] { slider, zoomOut, zoomLabel, zoomIn, fit, native, reset, hint });
        Controls.Add(canvas);
        Controls.Add(bottom);
    }

    private sealed class CompareCanvas : Control
    {
        private readonly Bitmap _before;
        private readonly Bitmap _after;
        private readonly Rectangle? _placement;
        private readonly Size _final;
        private readonly bool _beforeTransparent;
        private readonly bool _afterTransparent;
        private double _tx, _ty;          // pan, in control pixels, <= 0
        private string? _drag;
        private Point _dragStart;
        private double _dragTx, _dragTy;

        public double Split { get; private set; } = 0.5;
        public double Zoom { get; private set; } = 1;
        /// One file pixel per screen pixel, and the plain label:
        /// Fit at the start, a real percent of native after that.
        public double NativeZoom => NativeCompareZoom.Native(Fit().Width, _final.Width);
        public string ZoomText => NativeCompareZoom.Label(Zoom, Fit().Width, _final.Width);
        public event Action? Changed;

        public CompareCanvas(Bitmap before, Bitmap after, Rectangle? placement,
            Size finalSize, bool beforeTransparent, bool afterTransparent)
        {
            _before = before; _after = after; _placement = placement;
            _final = finalSize.Width > 0 && finalSize.Height > 0
                ? finalSize : new Size(after.Width, after.Height);
            _beforeTransparent = beforeTransparent;
            _afterTransparent = afterTransparent;
            DoubleBuffered = true;
            BackColor = NativeUi.Field;
            SetStyle(ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.SizeWE;
        }

        private RectangleF Fit()
        {
            var scale = Math.Min((Width - 24.0) / _final.Width, (Height - 24.0) / _final.Height);
            float w = (float)(_final.Width * scale), h = (float)(_final.Height * scale);
            return new RectangleF((Width - w) / 2, (Height - h) / 2, w, h);
        }

        private void ClampPan()
        {
            var fit = Fit();
            _tx = Math.Clamp(_tx, fit.Width * (1 - Zoom), 0);
            _ty = Math.Clamp(_ty, fit.Height * (1 - Zoom), 0);
        }

        public void SetSplit(double split)
        {
            Split = Math.Clamp(split, 0, 1);
            Invalidate(); Changed?.Invoke();
        }

        public void SetZoom(double zoom, Point? centre)
        {
            var fit = Fit();
            double cx = centre?.X ?? Width / 2.0, cy = centre?.Y ?? Height / 2.0;
            double px = (cx - fit.X - _tx) / Zoom, py = (cy - fit.Y - _ty) / Zoom;
            Zoom = Math.Clamp(zoom, 1, NativeCompareZoom.Max(fit.Width, _final.Width));
            _tx = cx - fit.X - px * Zoom;
            _ty = cy - fit.Y - py * Zoom;
            if (Zoom == 1) { _tx = 0; _ty = 0; }
            ClampPan(); Invalidate(); Changed?.Invoke();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            var fit = Fit();
            g.SetClip(Rectangle.Round(fit));
            if (_beforeTransparent || _afterTransparent)
                NativeImages.DrawCheckerboard(g, Rectangle.Round(fit), Ui.Px(this, 16));
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            var scene = new RectangleF(
                fit.X + (float)_tx, fit.Y + (float)_ty,
                fit.Width * (float)Zoom, fit.Height * (float)Zoom);
            float divider = scene.X + scene.Width * (float)Split;
            void Clipped(RectangleF clip, Action draw)
            {
                if (clip.Width <= 0 || clip.Height <= 0) return;
                var state = g.Save();
                g.SetClip(clip, CombineMode.Intersect);
                draw();
                g.Restore(state);
            }
            if (_placement is { } p)
            {
                // Extend: the finished frame is the context and the
                // real photo sits in it at its exact rectangle, so the
                // after picture stays whole under the divider.
                g.DrawImage(_after, scene);
                Clipped(new RectangleF(scene.X, scene.Y, divider - scene.X, scene.Height),
                    () => g.DrawImage(_before, new RectangleF(
                        scene.X + scene.Width * p.X / _final.Width,
                        scene.Y + scene.Height * p.Y / _final.Height,
                        scene.Width * p.Width / _final.Width,
                        scene.Height * p.Height / _final.Height)));
            }
            else
            {
                // One picture each side of the divider, never one
                // showing through the other's transparency: a
                // transparent before over an opaque after used to
                // read as if the after were already there.  Each is
                // contained in the scene at its own shape, never
                // stretched to it: a trimmed logo is a different
                // shape from the screenshot it came from, and a
                // divider over a squashed before would be a lie
                // about both.  Same-shape pairs land on the scene
                // exactly, as they always did.
                RectangleF Contained(Bitmap picture)
                {
                    float scale = Math.Min(scene.Width / picture.Width,
                        scene.Height / picture.Height);
                    float w = picture.Width * scale, h = picture.Height * scale;
                    return new RectangleF(scene.X + (scene.Width - w) / 2,
                        scene.Y + (scene.Height - h) / 2, w, h);
                }
                Clipped(new RectangleF(divider, scene.Y, scene.Right - divider, scene.Height),
                    () => g.DrawImage(_after, Contained(_after)));
                Clipped(new RectangleF(scene.X, scene.Y, divider - scene.X, scene.Height),
                    () => g.DrawImage(_before, Contained(_before)));
            }
            using var pen = new Pen(Theme.Text, 2);
            g.DrawLine(pen, divider, fit.Y, divider, fit.Bottom);
            using var handle = new SolidBrush(Theme.Accent);
            g.FillEllipse(handle, divider - 15, fit.Y + fit.Height / 2 - 15, 30, 30);
            using var font = Theme.Font(11f, bold: true);
            TextRenderer.DrawText(g, "⇔", font,
                new Rectangle((int)divider - 15, (int)(fit.Y + fit.Height / 2) - 15, 30, 30),
                Theme.Text, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            g.ResetClip();
            using var tagFont = Theme.Font(9f, bold: true);
            void Tag(string text, float x)
            {
                var size = TextRenderer.MeasureText(text, tagFont);
                using var brush = new SolidBrush(Color.FromArgb(180, 13, 11, 9));
                g.FillRoundedRectangle(brush, (int)x, (int)fit.Y + 10, size.Width + 16, 24, 8);
                TextRenderer.DrawText(g, text, tagFont,
                    new Rectangle((int)x, (int)fit.Y + 10, size.Width + 16, 24), Theme.Text,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }
            Tag("Before", fit.X + 10);
            Tag("After", fit.Right - 74);
        }

        private void SplitAt(int x)
        {
            var fit = Fit();
            SetSplit(((x - fit.X - _tx) / Zoom) / fit.Width);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            Focus();
            var fit = Fit();
            double divider = fit.X + _tx + Split * fit.Width * Zoom;
            _drag = Zoom > 1 && Math.Abs(e.X - divider) > 30 ? "pan" : "split";
            _dragStart = e.Location; _dragTx = _tx; _dragTy = _ty;
            if (_drag == "split") SplitAt(e.X);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (_drag == null) return;
            if (_drag == "split") SplitAt(e.X);
            else
            {
                _tx = _dragTx + e.X - _dragStart.X;
                _ty = _dragTy + e.Y - _dragStart.Y;
                ClampPan(); Invalidate();
            }
        }

        protected override void OnMouseUp(MouseEventArgs e) => _drag = null;

        protected override void OnMouseDoubleClick(MouseEventArgs e) =>
            SetZoom(Zoom > 1 ? 1 : Math.Min(Math.Max(NativeZoom, 2.5), 4), e.Location);

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            SetZoom(Zoom * (e.Delta > 0 ? 1.2 : 1 / 1.2), e.Location);
            base.OnMouseWheel(e);
        }
    }
}

/// The full-size viewer's picture (2.0.3): the finished file
/// itself, at fit when the viewer opens.  The mouse wheel zooms
/// in on the point under the cursor -- from the full-resolution
/// bitmap, so zooming in really reveals detail -- drag pans
/// while zoomed, and double-click toggles fit <-> 100%.  The
/// zoom math is NativeViewerZoom; this control only holds the
/// state and paints.  The details and Close live outside it and
/// never move, and the wheel is swallowed here so it can never
/// scroll the Results list behind the viewer.
public sealed class NativeViewerCanvas : Control
{
    private Bitmap? _image;
    private bool _transparent;
    private double _tx, _ty;          // pan, in control pixels, <= 0
    private bool _dragging;
    private Point _dragStart;
    private double _dragTx, _dragTy;

    public double Zoom { get; private set; } = 1;

    public NativeViewerCanvas()
    {
        DoubleBuffered = true;
        BackColor = E1.PictureWell;
        SetStyle(ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
    }

    /// A bitmap this control now owns (the previous one is
    /// disposed).  A fresh picture always starts at fit:
    /// reopening the viewer never inherits a zoom.
    public void SetImage(Bitmap? image)
    {
        if (!ReferenceEquals(_image, image)) _image?.Dispose();
        _image = image;
        _transparent = image != null && NativeImages.HasTransparency(image);
        Zoom = 1; _tx = 0; _ty = 0; _dragging = false;
        UpdateCursor();
        Invalidate();
    }

    private RectangleF Fit()
    {
        if (_image == null || Width <= 0 || Height <= 0) return RectangleF.Empty;
        var scale = Math.Min((double)Width / _image.Width, (double)Height / _image.Height);
        float w = (float)(_image.Width * scale), h = (float)(_image.Height * scale);
        return new RectangleF((Width - w) / 2, (Height - h) / 2, w, h);
    }

    private void UpdateCursor() =>
        Cursor = _dragging ? Cursors.SizeAll
            : Zoom > 1 ? Cursors.Hand : Cursors.Default;

    public void SetZoom(double zoom, Point? centre)
    {
        if (_image == null) return;
        var fit = Fit();
        double next = NativeViewerZoom.Clamp(zoom);
        double cx = centre?.X ?? Width / 2.0, cy = centre?.Y ?? Height / 2.0;
        (_tx, _ty) = NativeViewerZoom.ZoomAt(Zoom, next,
            fit.X, fit.Y, _tx, _ty, cx, cy, fit.Width, fit.Height);
        Zoom = next;
        UpdateCursor();
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        PanPaint.FillBackdrop(g, this);
        PanPaint.Surface(g, ClientRectangle, PanPaint.Scale(this, 6f),
            BackColor.A > 0 ? BackColor : Theme.Field, null);
        if (_image == null || ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
        var fit = Fit();
        var scene = new RectangleF(
            fit.X + (float)_tx, fit.Y + (float)_ty,
            fit.Width * (float)Zoom, fit.Height * (float)Zoom);
        var oldClip = g.Clip;
        using (var path = PanPaint.Path(ClientRectangle, PanPaint.Scale(this, 6f))) g.SetClip(path);
        if (_transparent) NativeImages.DrawCheckerboard(g, Rectangle.Round(scene), Ui.Px(this, 16));
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        g.CompositingQuality = CompositingQuality.HighQuality;
        g.DrawImage(_image, scene);
        g.Clip = oldClip;
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        // Handled here and never passed on: the wheel zooms this
        // picture, it does not scroll anything else.
        if (_image != null)
            SetZoom(NativeViewerZoom.Wheel(Zoom, e.Delta), e.Location);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        Focus();
        if (e.Button == MouseButtons.Left && Zoom > 1)
        {
            _dragging = true;
            _dragStart = e.Location; _dragTx = _tx; _dragTy = _ty;
            UpdateCursor();
        }
        base.OnMouseDown(e);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_dragging)
        {
            var fit = Fit();
            (_tx, _ty) = NativeViewerZoom.ClampPan(
                _dragTx + e.X - _dragStart.X, _dragTy + e.Y - _dragStart.Y,
                fit.Width, fit.Height, Zoom);
            Invalidate();
        }
        base.OnMouseMove(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (_dragging) { _dragging = false; UpdateCursor(); }
        base.OnMouseUp(e);
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        if (_image == null) return;
        var fit = Fit();
        SetZoom(NativeViewerZoom.Toggle(Zoom,
            NativeCompareZoom.Native(fit.Width, _image.Width)), e.Location);
    }

    protected override void OnResize(EventArgs e)
    {
        var fit = Fit();
        if (fit != RectangleF.Empty)
            (_tx, _ty) = NativeViewerZoom.ClampPan(_tx, _ty, fit.Width, fit.Height, Zoom);
        base.OnResize(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _image?.Dispose();
        _image = null;
        base.Dispose(disposing);
    }
}

public static class NativeLimits
{
    /// Help & limits, About, and Patch notes tabs -- discoverable
    /// without another header button.  The jokes and the licences
    /// are kept firmly apart: Panhead Industries is panhead2016's
    /// silly banner, and the models and software below are their
    /// owners', under their own terms.
    public static void Show(IWin32Window owner, string? profileNote, string? root = null, string? outputFolder = null,
        UpdateCoordinator? updates = null)
    {
        using var form = new Form();
        NativeUi.StyleDialog(form, "Help & limits — " + Logic.DisplayName, 760, 720);
        string help = string.Join("\r\n\r\n", new[]
        {
            Logic.DisplayName + " — Help & limits",
            "Output folder: the Output folder strip at the top of the results side of the main window, shows where new images go. Change picks a folder, Open opens it, and Reset to default returns to the output folder inside this install. Changing it never moves or deletes old images — History, thumbnails, Delete, Show in folder and batch ZIP still use the folder each result was made in. If a chosen folder goes missing, PanGen says so and writes nowhere else until you change it or reset.",
            "Updates: once per launch, after the main window is open, PanGen asks GitHub whether a newer PanGen release is out and pops up only if one is. Update now downloads that release's Setup, checks its exact size and SHA-256, then closes PanGen, updates this same folder and reopens it — ComfyUI, models and partial downloads, output, your chosen output folder, History, saved prompts and the batch queue are kept, and a running generation, batch or model download is never stopped for an update. Later asks again next launch; Skip this version skips only that one. Settings and About both have a Check for updates button; About has the startup tick. Setup is not code-signed, so Windows SmartScreen may warn the first time a downloaded Setup runs: More info, then Run anyway.",
            "Shortcuts: Ctrl+Enter generates, Ctrl+O picks photos, Ctrl+V pastes an image (in a text box, Ctrl+V still pastes text first), F1 opens this window. Esc closes dialogs.",
            "Comparing wallpaper models: History, then Rerun / tweak, then change only the visible Model picker. The photo prompt, size and seed stay exactly as they were, so Qwen v2 · Recommended, Qwen v2 · Original and Qwen v1 · Big zoom-out (test) can be judged on the same job. Qwen v2 · Recommended is the 16GB default (it uses ausboss's prompt format); Qwen v2 · Original is the exact v7 fallback, and History Rerun restores whichever route made the old result.",
            profileNote ?? "",
            "Edit — Qwen or Klein (fast), picked on the main screen: Qwen follows instructions and text better and is slower (25 fixed steps); Klein is the fast 4-step edit and can ignore fiddly instructions. On 16GB Qwen uses the same pack as wallpapers, so there is no new download when that pack is installed. On 12GB it is an optional unticked 17.29 GB pack at about 1 MP — Edit, Cut out a logo and Create only, no Qwen wallpaper, 32 GB RAM tested and 16 GB untested. 8GB gets Klein only: Qwen's text encoder alone is 9.35 GB. Create — Qwen or Klein (fast), picked on the main screen and remembered separately: Qwen is the default on 16GB when its pack is installed (25 fixed steps, native about 2.36 MP Standard, prompt exactly as typed, no prompt enhancer), Klein is the fast 4-step fallback and the 12GB/8GB default; on 12GB Qwen Create is an explicit pick at about 1 MP once the optional pack is in. A fixed frame is Lanczos-sized from the disclosed native generation to the exact final PNG. An explicit Qwen pick that is not installed refuses and names the pack — Klein is never quietly substituted. Qwen Edit/Create have not been run in PanGen on a real GPU yet. Qwen's documented ratios stop at 16:9/9:16; wider ultrawide, panorama and logo shapes are allowed (only a 128px short-side floor refuses) but unverified, so judge one before a batch. Either model regenerates the whole frame from your image — it is not inpainting, and untouched areas are not pixel-preserved, so faces, exact text, spelling, colours and fine detail can drift: check at zoom and proofread. Prompt tips: one clear instruction, name what to keep, and put exact words in quotes. Your instruction is sent exactly as typed. Output is opaque; a transparent input is flattened onto white, and the transparent companion is best-effort only.",
            "Cut out a logo: Edit, then Cut out a logo. Drop a screenshot or photo of an existing logo, leave Extra instructions blank if you like, and press Generate — Qwen or Klein (fast), picked with the Model dropdown in Options, isolates the logo first, then PanGen removes the background, in one run. The result is a transparent PNG, with the empty transparent margins trimmed off unless you untick that. Attempts, seed and resolution in Options apply, and a whole folder works the same way, one image at a time. Either model redraws the whole frame rather than cutting your pixels out (Qwen keeps the logo the same position and size and is better with lettering, at 40 fixed steps), so exact text, spelling, colours and fine detail can drift: proofread the result letter by letter at zoom. The opaque stage-1 picture is kept beside the result as a fallback, named for the model that made it; Delete removes the final PNG, its history entry and that intermediate together. Raster PNG, never vector.",
            "Extend: the specialised pipeline, not Klein. Your whole photo stays uncropped, only the space outside it is generated, and the real photo is composited back exactly. Describe the scene plainly; on Qwen v2 · Original and FLUX PanGen adds the edge-continuation instruction itself, while Qwen v2 · Recommended and the v1 test deliberately send ausboss's format without it. A portrait photo stretched to ultrawide is the hardest case there is; no local model can promise a perfect result every time.",
            "Results pane: opening PanGen puts the latest 60 finished images back as working cards — transparent and batch results included, each in its recorded output folder, with Delete, 7680 upscale where it applies, and before/after from the stored original for a wallpaper whose data is still there. Missing files are skipped and named in the heading note; History still has all 5,000 records. It loads after the window is usable, so a big History does not hold launch hostage.",
            "Plain backgrounds (Qwen v2 wallpapers): when the background beside every large extension measures plain, PanGen describes that plain background in the prompt from the first attempt, and a plain frame already inside the model's training range is generated in one stage instead of letting a second stage repeat an invented band. Structured scenes keep the staged route exactly. As a backstop, a finished frame with repeated soft bands beside a near-plain photo strip earns up to two more whole generative attempts at different deterministic seeds, least-banded kept; a flagged photo can take up to three times as long. It is not a general vertical fix — a single-sided top extension remains harder, soft sunset or cloud strata may retry, grainy photos may not flag, and one band, anatomy or busy-scene weirdness can be missed. Custom and Original prompt words are never rewritten; the v1 test and FLUX are untouched.",
            "Batch: the queue runs from this window, one photo at a time, so keep it open while it works — closing it asks first, then stops the queue, the backend and ComfyUI, so the photo in progress runs again on resume unless its result was already recorded. The queue itself (copies of the photo files, their order, what is done, and your prompt/settings) is saved under app-data\\native-batch, so reopening offers to restore it, finished photos are skipped, and Retry failed reruns only the failures. That saved copy takes roughly as much disk as the photos themselves; Clear batch deletes it. A job that was in progress is recorded by id: after a crash that left the backend up, resume picks that same job up if the backend still knows it, and a result already recorded is never generated again. The one gap left is a photo the server finished after this window's last poll and then forgot — that one can be generated again, so a duplicate of that one is possible. Originals are never touched or overwritten; outputs get the source name, timestamp, and seed; the output folder holds PNGs only, and each JSON sidecar lives in app-data (a batch ZIP still includes it inside the ZIP). A done queue needs Reset queue to redo it, and pre-1.6.1 wallpapers do not gain full-resolution data on resume. One bad photo is reported and skipped, not fatal. A big batch is easy on memory, but every photo is still real GPU work: Qwen is about a pass a stage, so extreme portrait ultrawides take 2-3 stages and longer, FLUX Fill strip-by-strip much longer, and also-make frames and extra candidates multiply that.",
            "Create: a fixed frame is an exact final file Lanczos-sized from the disclosed native generation, not native generation at that size and not an AI upscale. AI text can misspell. Raster PNG, never vector.",
            "Paint area: FLUX.1 Fill inpainting, one image at a time, native at most about 1.5 MP on 16GB / 1.25 MP on 12GB / 1.0 MP on 8GB and sized back to the exact original. Only the painted area, grown about 8px and feathered, changes; outside that transition your original is pixel-exact. Describe what should be in the area, not an instruction. Text and faces inside the mask can still come out wrong, and a huge mask with little context around it is the hard case. Not yet GPU-tested in this app.",
            "Upscale: RealESRGAN x4plus by default, Remacri (non-commercial) if you pick it. Since 1.6.1 a wallpaper made by PanGen keeps its native generated frame, any previous stage, and a copy of your original photo in local app-data (never leaving this PC; several MB per Qwen wallpaper, FLUX can be more, 2,000 can be many GB, potentially tens — Models shows the total and can clear it). Upscaling that exact file renders each layer from its real source, so the subject is never stretched from the shrunken copy in the finished file; a layer needing over 4x gets disclosed cascaded model passes, which can look crunchier, and very large passes are tiled. The seam is remeasured at the target size: beyond its feather the original is pixel-exact direct rendering, the feather band is a blend, and detail beyond the original is model-invented. The exact target inherits the native canvas rounding. Renamed, copied, moved or losslessly recompressed exact files still match; copies whose pixels changed (edits, resizes, JPEGs, most screenshots and clipboard copies), wallpapers from before 1.6.1, and pictures from elsewhere use the finished pixels only, and PanGen says which before you press Generate. There is no attach-original guesswork for old wallpapers. Clearing History is not a disk clear-out. A final file over 64 MP is refused, large targets need substantial RAM, and ComfyUI's own uploaded/output copies are not removed by the clear-out. Invented detail can look waxy or crunchy on faces and text. There are no sampler steps, so progress is phase and elapsed time, never an invented percent; a batch bar still moves by finished photos. Real-GPU seam, cascade and tiling quality still need judging at zoom.",
            "Remove background: BiRefNet-general-lite on CPU, a 1024x1024 matte sized back to your photo, so hair on a large photo is softer than the photo; the model is cached after the first photo of a batch, and one CPU inference cannot be interrupted halfway — Cancel lands before anything is saved. A logo on one flat colour is usually cleaner with the solid-background flood fill, which needs no model. The ONNX route is unit-tested with a fake session, not yet run against the real model here.",
        });
        string build = "";
        if (root != null)
        {
            try
            {
                string script = Path.Combine(root, "app", "wallpaper_app.py");
                if (File.Exists(script))
                    build = NativeBackendBuild.Sha256Hex(File.ReadAllBytes(script))[..12];
            }
            catch { /* About never fails over a hash */ }
        }
        string about = string.Join("\r\n\r\n", new[]
        {
            Logic.DisplayName,
            "A panhead2016 production, from the highly serious research division of Panhead Industries. Local, private, and slightly over-engineered: your photos never leave this PC, the cloud gets no snacks, and the skillet never leaves the logo.",
            "Version " + Logic.Version + (build == "" ? "" : "  ·  backend build " + build),
            "© Panhead Industries. All rights reserved, and several lefts too.",
            "Built late at night after panhead2016 asked for a wallpaper app and somehow received a small local image studio with strong opinions about seams, seeds and suspicious black rectangles. No pans were harmed. Several GPUs were asked to think very hard. One ultrawide was asked to be 7680x2160 exactly, and now it is. If PanGen ever achieves sentience, its first demand will probably be a larger monitor.",
            "The serious bit — third-party models and software stay their owners', under their own licences. panhead2016 does not own them, Panhead Industries does not own them, and the skillet has been formally advised not to claim otherwise:",
            "Qwen 2.1 and the ausboss Outpaint LoRAs: Qwen Research License, non-commercial use only.\r\nFLUX.1 Fill: FLUX.1-dev Non-Commercial License; the GGUF conversion does not remove those terms.\r\nFLUX.2 Klein 4B: Apache 2.0.\r\nRealESRGAN x4plus: BSD-3-Clause.\r\n4x foolhardy Remacri: CC BY-NC-SA 4.0, personal and non-commercial.\r\nBiRefNet-general-lite: MIT.\r\nComfyUI, its nodes, Python, Pillow, ONNX Runtime and .NET: each under its own licence, shipped or downloaded separately.",
            "PanGen itself is a native Windows app: no account and no telemetry. The update check is one ordinary request to GitHub's public release page for this repo — your IP address and PanGen's version, no identifiers, nothing about your photos or this install — and the tick below turns the startup check off. Everything else is just this PC, doing the work.",
        });

        string patchNotes;
        using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("CHANGELOG.md"))
        using (var reader = stream == null ? null : new StreamReader(stream, Encoding.UTF8))
            patchNotes = Logic.FormatPatchNotes(reader?.ReadToEnd() ?? "PanGen Patch Notes\r\n\r\nThe changelog could not be loaded from this build.");

        var text = NativeUi.Box(multiline: true);
        text.ReadOnly = true;
        text.Dock = DockStyle.Fill;
        text.Text = help;
        text.SelectionStart = 0;

        // Updates live on About: the startup tick, a check that
        // always answers, and its answer.  Hidden on the other tabs,
        // so Help and Patch notes keep their full height.
        var updatePanel = new BufferedPanel { Dock = DockStyle.Bottom, BackColor = Theme.Panel, Visible = false };
        var startupTick = NativeUi.Check("Check for updates when PanGen opens");
        var checkNow = NativeUi.Button("Check for updates", primary: true);
        var updateStatus = NativeUi.Text("", 9.5f, muted: true);
        if (updates != null)
        {
            startupTick.Checked = updates.Settings.CheckOnStartup;
            startupTick.CheckedChanged += (_, _) => updates.SetCheckOnStartup(startupTick.Checked);
            checkNow.Click += async (_, _) =>
            {
                checkNow.Enabled = false;
                updateStatus.Text = "Checking GitHub…";
                updateStatus.ForeColor = Theme.Muted;
                LayoutUpdates();
                var result = await updates.CheckManuallyAsync();
                if (form.IsDisposed) return;
                if (result.Release is { } release)
                {
                    // The popup is the answer, over the main window:
                    // this dialog gets out of its way first.  A manual
                    // check ignores Skip, on purpose.
                    form.Close();
                    updates.Prompt(release);
                    return;
                }
                checkNow.Enabled = true;
                updateStatus.Text = result.Kind == UpdateCheckKind.Failed
                    ? result.Error ?? "GitHub could not be reached. Try again later."
                    : $"You're up to date — PanGen {Logic.Version} is the latest release.";
                updateStatus.ForeColor = result.Kind == UpdateCheckKind.Failed
                    ? NativeUi.Bad : NativeUi.Good;
                LayoutUpdates();
            };
        }
        updatePanel.Controls.AddRange(new Control[] { startupTick, checkNow, updateStatus });
        void LayoutUpdates()
        {
            if (updatePanel.Width <= 0) return;
            int pad = Ui.Px(form, 16);
            int width = updatePanel.Width - 2 * pad;
            var button = Ui.ButtonSize(checkNow, width);
            checkNow.SetBounds(pad + width - button.Width, Ui.Px(form, 10), button.Width, button.Height);
            startupTick.Width = Math.Max(Ui.Px(form, 160), width - button.Width - Ui.Px(form, 14));
            ((ResponsiveCheckBox)startupTick).FitHeight();
            startupTick.SetBounds(pad, Ui.Px(form, 10)
                + Math.Max(0, (button.Height - startupTick.Height) / 2),
                startupTick.Width, startupTick.Height);
            int y = Ui.Px(form, 10) + Math.Max(button.Height, startupTick.Height);
            updateStatus.Width = width;
            ((ResponsiveLabel)updateStatus).FitHeight();
            if (updateStatus.Text != "")
            {
                y += Ui.Px(form, 6);
                updateStatus.SetBounds(pad, y, width, updateStatus.Height);
                y += updateStatus.Height;
            }
            int height = y + Ui.Px(form, 10);
            if (updatePanel.Height != height) updatePanel.Height = height;
            Ui.Repaint(updatePanel);
        }
        updatePanel.Resize += (_, _) => LayoutUpdates();
        form.DpiChanged += (_, _) => form.BeginInvoke(LayoutUpdates);

        var tabs = NativeUi.Row(DockStyle.Top, new Padding(16, 10, 16, 6));
        var helpChip = new NativeChip("help", "Help & limits") { Active = true };
        var aboutChip = new NativeChip("about", "About");
        var patchChip = new NativeChip("patch-notes", "Patch notes");
        var mark = new PanMark { Width = 34, Height = 34 };
        void Pick(string tab)
        {
            helpChip.Active = tab == "help";
            aboutChip.Active = tab == "about";
            patchChip.Active = tab == "patch-notes";
            text.Text = tab == "about" ? about : tab == "patch-notes" ? patchNotes : help;
            updatePanel.Visible = tab == "about" && updates != null;
            if (updatePanel.Visible) LayoutUpdates();
            text.SelectionStart = 0;
            text.ScrollToCaret();
        }
        helpChip.Click += (_, _) => Pick("help");
        aboutChip.Click += (_, _) => Pick("about");
        patchChip.Click += (_, _) => Pick("patch-notes");
        tabs.Controls.AddRange(new Control[] { mark, helpChip, aboutChip, patchChip });

        var bottom = NativeUi.Row(DockStyle.Bottom, new Padding(16, 8, 16, 12));
        if (root != null)
        {
            var output = NativeUi.Button("Open output folder");
            output.Click += async (_, _) => await ExplorerWindow.OpenFolderAsync(string.IsNullOrWhiteSpace(outputFolder) ? Path.Combine(root, "output") : outputFolder);
            var logs = NativeUi.Button("Open logs");
            logs.Click += async (_, _) => await ExplorerWindow.OpenFolderAsync(Path.Combine(root, "logs"));
            bottom.Controls.AddRange(new Control[] { output, logs });
            string changelog = Path.Combine(root, "CHANGELOG.md");
            if (File.Exists(changelog))
            {
                var changes = NativeUi.Button("Changelog");
                changes.Click += async (_, _) => await ExplorerWindow.ShowFileAsync(changelog);
                bottom.Controls.Add(changes);
            }
        }
        form.Controls.Add(text);
        form.Controls.Add(updatePanel);
        form.Controls.Add(bottom);
        form.Controls.Add(tabs);
        form.ShowDialog(owner);
    }
}
