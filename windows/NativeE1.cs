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

    // Mockup colours that are not Theme tokens (render_concepts.py).
    public static readonly Color Toolbar = Color.FromArgb(28, 30, 43);
    public static readonly Color Inset = Color.FromArgb(33, 36, 51);
    public static readonly Color PictureWell = Color.FromArgb(19, 20, 29);
    public static readonly Color Faint = Color.FromArgb(128, 134, 154);
    public static readonly Color Green = Color.FromArgb(74, 200, 140);
    public static readonly Color GenerateOff = Color.FromArgb(88, 66, 160);
    public static readonly Color GenerateOffText = Color.FromArgb(226, 218, 250);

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
