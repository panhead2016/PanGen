using System;
using System.Drawing;
using System.Windows.Forms;

namespace LocalGenerator;

/// E1 (2.0, chosen 2026-12-16): left controls, results right, laid
/// out in the mockup's own design pixels.  The mockup was rendered at
/// a 3823x2128 window, so that window gets it 1:1 -- 132px toolbar,
/// 900px panel, 28px field text, the lot.  Smaller windows scale the
/// same drawing down (1920x1080 lands at almost exactly half, which
/// is ordinary desktop size) instead of reflowing controls into
/// different shapes, and the panel scrolls when a window is too short
/// for even the floor size.  Physical client pixels drive it, not the
/// Windows DPI percentage: a 3823px-wide window looks like the mockup
/// at 100%, 125% or 200% scaling alike, because the mockup is what
/// that many pixels should show.
public static class E1
{
    public const int DesignWidth = 3823;
    public const int DesignHeight = 2128;

    // G1 mockup colours that are not Theme tokens (cast iron + amber).
    public static readonly Color Toolbar = Color.FromArgb(27, 23, 20);
    public static readonly Color Inset = Color.FromArgb(34, 29, 25);
    public static readonly Color PictureWell = Color.FromArgb(18, 16, 14);
    /// The same well while its tile is hovered (H1): #12100E ->
    /// #1E1915, a slight lift in the letterbox only -- the picture
    /// itself is never tinted or washed.
    public static readonly Color PictureWellHover = Color.FromArgb(30, 25, 21);
    public static readonly Color Faint = Color.FromArgb(157, 142, 125);
    public static readonly Color Green = Color.FromArgb(74, 200, 140);
    public static readonly Color GenerateOff = Color.FromArgb(201, 122, 36);
    public static readonly Color GenerateOffText = Color.FromArgb(32, 19, 7);
    public static readonly Color Generate = Color.FromArgb(201, 122, 36);      // #C97A24
    public static readonly Color GenerateHover = Color.FromArgb(217, 137, 46);
    public static readonly Color GeneratePressed = Color.FromArgb(180, 106, 29);
    public static readonly Color OnAccent = Color.FromArgb(36, 21, 5);          // #241505
    public static readonly Color Scroll = Color.FromArgb(92, 77, 61);           // #5C4D3D
    public static readonly Color MenuBg = Color.FromArgb(43, 37, 31);           // #2B251F
    public static readonly Color MenuBorder = Color.FromArgb(102, 85, 68);      // #665544
    public static readonly Color Shadow = Color.FromArgb(13, 11, 9);            // #0D0B09
    public static readonly Color BannerBg = Color.FromArgb(30, 58, 50);
    public static readonly Color BannerLine = Color.FromArgb(58, 130, 102);
    public static readonly Color BannerButton = Color.FromArgb(36, 72, 62);
    public static readonly Color BannerText = Color.FromArgb(205, 232, 220);
    public static readonly Color BannerHead = Color.FromArgb(170, 240, 205);

    /// Design pixels -> device pixels for this client size.  Height
    /// leads (the panel is a vertical drawing); width only reins it
    /// in on a tall narrow window, where a height-only scale would
    /// leave no room for results.  The floor keeps text readable on
    /// small screens -- scrolling takes over below it.
    public static double Scale(int clientWidth, int clientHeight)
    {
        if (clientWidth <= 0 || clientHeight <= 0) return 0.5;
        double byHeight = (double)clientHeight / DesignHeight;
        double byWidth = clientWidth / 2600.0;
        return Math.Clamp(Math.Min(byHeight, byWidth), 0.42, 1.10);
    }

    public static int Px(double scale, int design) =>
        (int)Math.Round(design * scale);

    /// The old 96-DPI logical unit, E1-flavoured: existing painted
    /// controls were authored at half the mockup (a 7px radius, an
    /// 18px tick box), so inside the main window one logical unit is
    /// two design pixels.  Null anywhere else (dialogs, Setup), where
    /// real DPI still rules.
    public static double? Unit(Control c)
    {
        for (Control? p = c; p != null; p = p.Parent)
            if (p is NativeMainForm main) return main.DesignScale * 2.0;
        return null;
    }

    /// A font at an exact design-pixel size.  Pixels, not points, so
    /// Windows' DPI percentage cannot scale it a second time on top
    /// of the design scale.
    public static Font Font(double scale, float designPx, bool bold = false,
        bool semibold = false) =>
        Theme.FontPx(Math.Max(7f, designPx * (float)scale), bold, semibold);
}

/// A mockup field (68 design px, rounded card) around a real TextBox
/// or NumericUpDown, whose native height is font-sized and cannot be
/// stretched.  The inner control keeps caret, spinner and keyboard;
/// the host is the shape.
public sealed class E1FieldHost : Panel
{
    private readonly Control _inner;
    private readonly PanStepper? _stepper;
    public E1FieldHost(Control inner)
    {
        _inner = inner;
        DoubleBuffered = true;
        BackColor = Theme.Panel;
        SetStyle(ControlStyles.ResizeRedraw, true);
        if (inner is TextBox t) t.BorderStyle = BorderStyle.None;
        if (inner is NumericUpDown n) n.BorderStyle = BorderStyle.None;
        inner.BackColor = Theme.Surface;
        Controls.Add(inner);
        if (inner is NumericUpDown number)
        {
            _stepper = new PanStepper(number);
            Controls.Add(_stepper);
            _stepper.BringToFront();
        }
        inner.GotFocus += (_, _) => Invalidate();
        inner.LostFocus += (_, _) => Invalidate();
        Click += (_, _) => _inner.Focus();
    }
    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        int left = Ui.Px(this, 12), right = Ui.Px(this, 6);
        int h = Math.Min(Height - Ui.Px(this, 8), Ui.LineHeight(_inner) + Ui.Px(this, 6));
        _inner.SetBounds(left, Math.Max(0, (Height - h) / 2),
            Math.Max(1, Width - left - right), Math.Max(1, h));
        // Over the native spinner, chevrons centred at the mockup's
        // 42 design px from the edge.
        if (_stepper != null)
        {
            int w = Ui.Px(this, 36);
            _stepper.SetBounds(Width - w - Ui.Px(this, 3), Ui.Px(this, 3),
                w, Math.Max(1, Height - Ui.Px(this, 6)));
            _stepper.BringToFront();
        }
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        PanPaint.FillBackdrop(g, this);
        PanPaint.Surface(g, ClientRectangle, PanPaint.Scale(this, 6f), Theme.Surface,
            _inner.Focused ? Theme.Accent : Theme.Line,
            Math.Max(1f, PanPaint.Scale(this, 1f)));
    }
}
