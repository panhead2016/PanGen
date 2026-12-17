using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace LocalGenerator;

/// F1b + G1 (chosen 2026-12-16): the controls the tile-only layout
/// needs -- a one-line label that can never peek a second line, the
/// green Complete! banner, the custom cast-iron tile menu, and a dark
/// stepper over a NumericUpDown's white native spinner.  All painted
/// from the G1 tokens; geometry stays the caller's, like every other
/// hand-painted control here.

/// One line, ellipsised, in exactly the bounds it was given.  The
/// responsive label re-measured its own wrapped height on resize, so
/// a long prompt preview grew past its card and a second line peeked
/// out underneath (real Windows, 2026-12-16).  This one cannot: no
/// wrapping, no self-sizing, one line or an ellipsis.
public sealed class PanLineLabel : Label
{
    /// The surface it sits on (a card, by default), filled first so
    /// no stale glyphs survive a text change.
    public Color Fill = Theme.Surface;

    public PanLineLabel(string text = "")
    {
        Text = text;
        AutoSize = false;
        UseMnemonic = false;
        BackColor = Theme.Surface;
        ForeColor = Theme.Text;
        SetStyle(PanPaint.Painted, true);
        DoubleBuffered = true;
    }

    protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); Invalidate(); }
    protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); Invalidate(); }
    protected override void OnForeColorChanged(EventArgs e) { base.OnForeColorChanged(e); Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        // On a hovered tile the label's own rectangle follows the
        // card surface, or the title would sit in a resting-colour box.
        PanPaint.FillExact(e.Graphics, ClientRectangle,
            Parent is NativeCard { Hovered: true } && Fill == Theme.Surface
                ? Theme.Surface2 : Fill);
        TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, ForeColor,
            TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix
                | TextFormatFlags.VerticalCenter);
    }
}

/// The green Complete! banner above Results (F1b): a tick, what
/// finished and its size, View, and a dismiss cross.  It replaces the
/// old toast label; the main window owns the ~6 second timer and the
/// fade (Fade blends every colour toward the window, because a
/// WinForms control has no opacity of its own), and the NEW badge on
/// the tile stays after the banner goes.
public sealed class PanCompleteBanner : Control
{
    public string Detail = "";
    /// 1 = fully shown, 0 = blended into the window.
    public double Fade = 1.0;
    public event Action? ViewClicked;
    public event Action? Dismissed;
    private bool _hoverView, _hoverCross;

    public PanCompleteBanner()
    {
        BackColor = Theme.Bg;
        DoubleBuffered = true;
        TabStop = false;
        SetStyle(PanPaint.Painted, true);
    }

    private int Px(int logical) => Ui.Px(this, logical);
    // The mockup's places, in logical units (design / 2): View is
    // 300..150 design px from the right, the cross centred 72 in.
    private Rectangle ViewRect => new(Width - Px(150), Px(8),
        Px(75), Math.Max(1, Height - Px(16)));
    private Rectangle CrossRect => new(Width - Px(56), 0, Px(40), Height);

    protected override void OnMouseMove(MouseEventArgs e)
    {
        bool view = ViewRect.Contains(e.Location), cross = CrossRect.Contains(e.Location);
        if (view != _hoverView || cross != _hoverCross)
        { _hoverView = view; _hoverCross = cross; Invalidate(); }
        Cursor = view || cross ? Cursors.Hand : Cursors.Default;
        base.OnMouseMove(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    { _hoverView = _hoverCross = false; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left)
        {
            if (ViewRect.Contains(e.Location)) ViewClicked?.Invoke();
            else if (CrossRect.Contains(e.Location)) Dismissed?.Invoke();
        }
        base.OnMouseUp(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        Color C(Color c) => PanPaint.Blend(Theme.Bg, c, (float)Math.Clamp(Fade, 0, 1));
        PanPaint.FillExact(g, ClientRectangle, Theme.Bg);
        PanPaint.Surface(g, ClientRectangle, PanPaint.Scale(this, 8f), C(E1.BannerBg),
            C(E1.BannerLine), Math.Max(1f, PanPaint.Scale(this, 1f)));
        double u = E1.Unit(this) ?? DeviceDpi / 96.0;
        // Tick in a green circle, at the mockup's place.
        int d = Px(20);
        var circle = new Rectangle(Px(14), (Height - d) / 2, d, d);
        using (var brush = new SolidBrush(C(E1.Green))) g.FillEllipse(brush, circle);
        using (var pen = new Pen(C(Color.FromArgb(16, 34, 28)), Math.Max(1.6f, PanPaint.Scale(this, 2.5f)))
               { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            g.DrawLines(pen, new[]
            {
                new PointF(circle.X + d * 0.26f, circle.Y + d * 0.54f),
                new PointF(circle.X + d * 0.44f, circle.Y + d * 0.72f),
                new PointF(circle.X + d * 0.76f, circle.Y + d * 0.30f),
            });
        using var head = Theme.FontPx((float)(16 * u), bold: true);
        using var plain = Theme.FontPx((float)(13.5 * u));
        using var semi = Theme.FontPx((float)(13 * u), semibold: true);
        int headX = Px(46);
        int headW = TextRenderer.MeasureText(g, "Complete!", head).Width;
        TextRenderer.DrawText(g, "Complete!", head,
            new Rectangle(headX, 0, headW + Px(6), Height), C(E1.BannerHead),
            TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter);
        int detailX = headX + headW + Px(22);
        TextRenderer.DrawText(g, Detail, plain,
            new Rectangle(detailX, 0, Math.Max(1, ViewRect.X - detailX - Px(14)), Height),
            C(E1.BannerText),
            TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix
                | TextFormatFlags.VerticalCenter);
        PanPaint.Surface(g, ViewRect, PanPaint.Scale(this, 6f),
            C(_hoverView ? Color.FromArgb(44, 86, 74) : E1.BannerButton), C(E1.BannerLine),
            Math.Max(1f, PanPaint.Scale(this, 1f)));
        TextRenderer.DrawText(g, "View", semi, ViewRect, C(Theme.Text),
            TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix
                | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        using var crossFont = Theme.FontPx((float)(19 * u));
        TextRenderer.DrawText(g, "×", crossFont, CrossRect,
            C(_hoverCross ? Theme.Text : Color.FromArgb(170, 200, 190)),
            TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix
                | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }
}

/// One tile-menu row.  SeparatorBefore draws the quiet line Delete
/// sits under; Danger is the G1 red, text only.
public sealed record PanMenuItem(string Text, Func<Task> Work,
    bool Danger = false, bool SeparatorBefore = false);

/// The ··· menu, custom and cast iron (F1b): a borderless popup in
/// the mockup's own colours and row height, never the system menu.
/// It opens upward from the ··· button -- its bottom on the button's
/// bottom, its right on the button's right, exactly where the mockup
/// draws it -- unless that would leave the working area, when it
/// opens below instead.  Mouse, arrows, Enter and Escape all work;
/// clicking anywhere else closes it and does nothing else.
public sealed class PanTileMenu : Form
{
    private readonly List<PanMenuItem> _items;
    private readonly Action<Exception> _onError;
    private readonly double _unit;
    private int _hover;
    private bool _done;

    private PanTileMenu(List<PanMenuItem> items, double unit, Action<Exception> onError)
    {
        _items = items; _unit = unit; _onError = onError;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        BackColor = E1.MenuBg;
        DoubleBuffered = true;
        KeyPreview = true;
        SetStyle(ControlStyles.ResizeRedraw, true);
        Deactivate += (_, _) => { if (!_done) Close(); };
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ClassStyle |= 0x00020000;   // CS_DROPSHADOW
            return cp;
        }
    }

    private int Px(int logical) => (int)Math.Round(logical * _unit);
    private int RowHeight => Px(33);
    private int Pad => Px(7);

    public static void Show(Form owner, Control anchor, List<PanMenuItem> items,
        Action<Exception> onError)
    {
        if (items.Count == 0) return;
        double unit = E1.Unit(anchor) ?? anchor.DeviceDpi / 96.0;
        var menu = new PanTileMenu(items, unit, onError);
        int w = menu.Px(210);
        using (var font = Theme.FontPx((float)(13.5 * unit), semibold: true))
            foreach (var item in items)
                w = Math.Max(w, TextRenderer.MeasureText(item.Text, font).Width + menu.Px(34));
        int h = menu.RowHeight * items.Count + menu.Pad * 2;
        var button = anchor.RectangleToScreen(anchor.ClientRectangle);
        var work = Screen.FromControl(anchor).WorkingArea;
        // Never bigger than the screen it opens on, then placed (and
        // flipped/clamped) by the one tested rule, LayoutLogic.
        w = Math.Min(w, work.Width); h = Math.Min(h, work.Height);
        menu.ClientSize = new Size(w, h);
        using (var path = PanPaint.Path(new RectangleF(0, 0, w, h), menu.Px(8)))
            menu.Region = new Region(path);
        var (x, y) = LayoutLogic.PopupPlace(button.Right, button.Bottom, w, h,
            work.Left, work.Top, work.Right, work.Bottom, menu.Px(4));
        menu.Location = new Point(x, y);
        menu.Show(owner);
        menu.Focus();
    }

    private int RowAt(Point p) =>
        p.Y < Pad || p.Y >= Pad + RowHeight * _items.Count ? -1 : (p.Y - Pad) / RowHeight;

    protected override void OnMouseMove(MouseEventArgs e)
    {
        int row = RowAt(e.Location);
        if (row >= 0 && row != _hover) { _hover = row; Invalidate(); }
        Cursor = row >= 0 ? Cursors.Hand : Cursors.Default;
        base.OnMouseMove(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left && RowAt(e.Location) is { } row && row >= 0)
            Pick(row);
        base.OnMouseUp(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        switch (e.KeyCode)
        {
            case Keys.Escape: e.Handled = true; Close(); return;
            case Keys.Down: e.Handled = true; _hover = Math.Min(_items.Count - 1, _hover + 1); Invalidate(); return;
            case Keys.Up: e.Handled = true; _hover = Math.Max(0, _hover - 1); Invalidate(); return;
            case Keys.Enter or Keys.Space: e.Handled = true; Pick(_hover); return;
        }
        base.OnKeyDown(e);
    }

    private void Pick(int row)
    {
        if (_done || row < 0 || row >= _items.Count) return;
        _done = true;
        var work = _items[row].Work;
        Close();
        _ = Run(work);
    }

    private async Task Run(Func<Task> work)
    {
        // On the UI thread, like the button click it replaces: the
        // work touches controls before its first await.
        try { await work(); }
        catch (Exception e) { _onError(e); }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        PanPaint.Surface(g, ClientRectangle, Px(8), E1.MenuBg, E1.MenuBorder,
            Math.Max(1f, (float)_unit));
        using var font = Theme.FontPx((float)(13.5 * _unit), semibold: true);
        for (int i = 0; i < _items.Count; i++)
        {
            int y = Pad + i * RowHeight;
            if (_items[i].SeparatorBefore)
                using (var pen = new Pen(Theme.Line, Math.Max(1f, (float)_unit)))
                    g.DrawLine(pen, Px(10), y + 1, Width - Px(10), y + 1);
            if (i == _hover)
                PanPaint.Surface(g, new Rectangle(Px(5), y, Width - Px(10), RowHeight),
                    Px(5), Theme.AccentSoft, null);
            TextRenderer.DrawText(g, _items[i].Text, font,
                new Rectangle(Px(17), y, Math.Max(1, Width - Px(24)), RowHeight),
                _items[i].Danger ? NativeUi.Bad : Theme.Text,
                TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix
                    | TextFormatFlags.VerticalCenter);
        }
    }
}

/// A dark stepper over a NumericUpDown's white native spinner (the
/// one white control left in the panel, real Windows 2026-12-16).
/// The real control keeps the value, the caret and the arrow keys;
/// this covers its spinner with the mockup's two chevrons and steps
/// the same value, clamped to the same minimum and maximum.
public sealed class PanStepper : Control
{
    private readonly NumericUpDown _number;
    private int _hover;   // -1 none, 0 up, 1 down

    public PanStepper(NumericUpDown number)
    {
        _number = number;
        _hover = -1;
        BackColor = Theme.Surface;
        Cursor = Cursors.Hand;
        TabStop = false;
        DoubleBuffered = true;
        SetStyle(PanPaint.Painted, true);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        int half = e.Y < Height / 2 ? 0 : 1;
        if (half != _hover) { _hover = half; Invalidate(); }
        base.OnMouseMove(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    { _hover = -1; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left && _number.Enabled)
        {
            decimal step = _number.Increment == 0 ? 1 : _number.Increment;
            _number.Value = Math.Clamp(
                _number.Value + (e.Y < Height / 2 ? step : -step),
                _number.Minimum, _number.Maximum);
            _number.Focus();
        }
        base.OnMouseDown(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        PanPaint.FillExact(g, ClientRectangle, Theme.Surface);
        float cx = Width / 2f;
        float w = Height * 0.12f, h = Height * 0.06f;
        void Chevron(float cy, bool up, bool hot)
        {
            using var pen = new Pen(hot ? Theme.Text : Theme.Muted,
                Math.Max(1.2f, PanPaint.Scale(this, 2f)))
            { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            g.DrawLines(pen, up
                ? new[] { new PointF(cx - w, cy + h), new PointF(cx, cy - h), new PointF(cx + w, cy + h) }
                : new[] { new PointF(cx - w, cy - h), new PointF(cx, cy + h), new PointF(cx + w, cy - h) });
        }
        Chevron(Height * 0.29f, up: true, _hover == 0);
        Chevron(Height * 0.71f, up: false, _hover == 1);
    }
}
