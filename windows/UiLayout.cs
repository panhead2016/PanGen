using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows.Forms;

namespace LocalGenerator;

// The one DPI/layout system for every native window: MANUAL ONLY.
//
// History, honestly: the first build left fixed 96-DPI boxes under
// scaled fonts (clipped text).  The second declared WinForms
// AutoScaleMode.Dpi in Theme.Style -- before any control existed and
// with layout not suspended, so when the autoscale pass ran relative to
// control creation was a timing hazard -- and then ALSO hand-laid-out
// on Resize with DeviceDpi, measuring text with an unbounded proposed
// height into a manually-bounded column inside an AutoScroll panel,
// with no relayout on Shown.  On panhead2016's scaled monitor that produced
// a title sliver and a blank, scrollbar-less Setup.  The exact measured
// values in that run were not logged, so no single line is claimed as
// proven; the structure allowed one stale/bad total to clip every row
// under the title and suppress the scrollbar, while the docked footer
// stayed visible.  That whole class of failure is removed below.
//
// So there is now exactly one scaler, this file:
//   1. PerMonitorV2 process, AutoScaleMode.None on every form.
//      WinForms never rescales bounds or fonts behind our back; point
//      fonts already render at the monitor's DPI.
//   2. Window sizes are authored in 96-DPI logical units and applied
//      once on Load, when DeviceDpi is real (Ui.Window).
//   3. Hand layout runs on Shown, Resize and DpiChanged, converts
//      logical constants through Ui.Px, is reentrancy-guarded, and
//      scroll areas use AutoScrollMinSize over directly-placed rows
//      -- no intermediate column that can clip its children.
//   4. Text is measured on the control's own device context with a
//      FINITE proposed height and sanity-clamped
//      (LayoutLogic.SaneTextHeight); rows are stacked by
//      LayoutLogic.Stack, whose total always covers the last child.
//   5. Button/chip rows are RowPanel below, never FlowLayoutPanel.
//      The 2026-12-14 main window proved why: flow rows that were
//      Dock=Top + AutoSize and ALSO hand-placed had their manual
//      bounds overridden by the parent's dock layout, so the header
//      buttons sat on the title and every composer row piled up
//      hidden at the top of the composer while the gaps allocated
//      for them stayed blank.  A control is either docked or
//      hand-placed here, and a row's children are always placed by
//      LayoutLogic.WrapRows arithmetic.

public static class Ui
{
    /// Repaint one layout host's OWN background after a manual pass.
    /// Deliberately NOT recursive.
    ///
    /// Real Windows, 2026-12-14 (Wine was clean): hand-placed controls
    /// that shrank or moved during resize/generation left their old
    /// outlines behind -- duplicate result-card borders, a segmented
    /// progress bar, an extra drop rectangle and a second combo arrow.
    /// The hosts are opaque and double-buffered now (BufferedPanel,
    /// ResizeRedraw), and invalidating the host itself erases exactly
    /// the pixels a moved child vacated.  A recursive invalidate was tried
    /// first and rejected the same night: it also erases every child,
    /// so a progress poll visibly blanked the result picture and
    /// ghosted the prompt text once a second (panhead2016's video).  Child
    /// controls repaint themselves when they move, resize or change
    /// text; nothing here may ever invalidate a picture.
    public static void Repaint(Control c)
    {
        if (c.IsHandleCreated && !c.IsDisposed) c.Invalidate();
    }

    public static void RepaintHosts(params Control[] hosts)
    {
        foreach (var host in hosts) Repaint(host);
    }

    /// Logical 96-DPI units to this control's device pixels.  Inside
    /// the E1 main window the design scale rules instead of DPI
    /// (NativeE1.cs); dialogs and Setup keep real DPI.
    public static int Px(Control c, int logical) =>
        E1.Unit(c) is { } unit ? (int)Math.Round(logical * unit)
            : LayoutLogic.Px(c.DeviceDpi, logical);

    public static Padding Pad(Control c, int all) => new(Px(c, all));

    /// One real line of this control's font on its own monitor.
    /// Font.Height is a 96-DPI number, so it is never used directly.
    public static int LineHeight(Control c)
    {
        if (c.IsHandleCreated)
            using (var g = c.CreateGraphics())
                return TextRenderer.MeasureText(g, "Ag", c.Font).Height;
        return TextRenderer.MeasureText("Ag", c.Font).Height;
    }

    /// Height the wrapped text really needs at this width.  Finite
    /// proposed height, the control's own device context (so a second
    /// monitor's DPI is honoured), sanity-clamped: a measurement can
    /// never return a height that blanks a window.
    public static int MeasureHeight(Control c, string? text, int width, int reservedWidth = 0)
    {
        int inner = Math.Max(Px(c, 40), width - c.Padding.Horizontal - reservedWidth);
        int line = LineHeight(c);
        int measured = line;
        if (!string.IsNullOrEmpty(text))
        {
            var proposed = new Size(inner, 8192);
            var flags = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix;
            if (c.IsHandleCreated)
                using (var g = c.CreateGraphics())
                    measured = TextRenderer.MeasureText(g, text, c.Font, proposed, flags).Height;
            else
                measured = TextRenderer.MeasureText(text, c.Font, proposed, flags).Height;
        }
        return LayoutLogic.SaneTextHeight(measured, line, c.Padding.Vertical, Px(c, 4));
    }

    /// A single-line field (combo, text box, number) tall enough for its font.
    public static int FieldHeight(Control c) => LineHeight(c) + Px(c, 12);

    /// Author a window in 96-DPI logical units; apply the real device
    /// size once on Load, when DeviceDpi is the monitor's, then clamp.
    /// This replaces WinForms autoscaling for the top-level window.
    public static void Window(Form form, int width, int height, int minWidth = 0, int minHeight = 0)
    {
        form.ClientSize = new Size(width, height);
        if (minWidth > 0) form.MinimumSize = new Size(minWidth, minHeight);
        bool applied = false;
        form.Load += (_, _) =>
        {
            if (applied) return;
            applied = true;
            if (minWidth > 0)
                form.MinimumSize = new Size(LayoutLogic.Px(form.DeviceDpi, minWidth), LayoutLogic.Px(form.DeviceDpi, minHeight));
            form.ClientSize = new Size(LayoutLogic.Px(form.DeviceDpi, width), LayoutLogic.Px(form.DeviceDpi, height));
            // WinForms centred the unscaled window; centre the scaled
            // one too (Wine at 150/200% showed it right/down of centre).
            if (form.StartPosition == FormStartPosition.CenterScreen)
            {
                var work = Screen.FromControl(form).WorkingArea;
                form.Location = new Point(work.Left + (work.Width - form.Width) / 2,
                                          work.Top + (work.Height - form.Height) / 2);
            }
            else if (form.StartPosition == FormStartPosition.CenterParent && form.Owner != null)
                form.Location = new Point(form.Owner.Left + (form.Owner.Width - form.Width) / 2,
                                          form.Owner.Top + (form.Owner.Height - form.Height) / 2);
            ClampToWorkingArea(form);
        };
    }

    /// One line of this control's text, on its own device context.
    public static Size MeasureText(Control c, string? text)
    {
        if (string.IsNullOrEmpty(text)) return new Size(0, LineHeight(c));
        if (c.IsHandleCreated)
            using (var g = c.CreateGraphics())
                return TextRenderer.MeasureText(g, text, c.Font);
        return TextRenderer.MeasureText(text, c.Font);
    }

    public static Padding Scale(Control c, Padding logical) => new(
        Px(c, logical.Left), Px(c, logical.Top), Px(c, logical.Right), Px(c, logical.Bottom));

    // A button's padding as authored (96-DPI logical units), captured
    // the first time it is measured -- the only code that ever changes
    // a button's padding after construction is ButtonSize below, so
    // the first sighting is always the authored value.  Fonts are in
    // points and already render at the monitor's DPI; padding is in
    // pixels and would otherwise stay 96-DPI small around 200% text.
    private static readonly ConditionalWeakTable<Control, object> AuthoredPadding = new();

    /// The size a button really needs: its measured text plus its
    /// DPI-scaled padding, capped at `maxWidth` with the wrapped
    /// height re-measured (a long label in a narrow window wraps
    /// instead of running off the edge).  Measured, never
    /// GetPreferredSize: AutoSize is off once a button is hand-placed,
    /// and preferred sizes are exactly the WinForms guesswork this
    /// file exists to avoid.
    public static Size ButtonSize(Button b, int maxWidth = 0)
    {
        var logical = (Padding)AuthoredPadding.GetValue(b, static c => c.Padding);
        var padding = Scale(b, logical);
        // The authored padding is SIZING only; the control itself gets
        // none.  WinForms also subtracts Control.Padding (plus its own
        // border/focus insets) from the rectangle it draws the label
        // into, so leaving it set shrank that rectangle a second time:
        // rendered 2026-12-14, every 96-DPI button label wrapped or
        // clipped ("Saved", "Model", "Aut", "Generat") and 144-DPI
        // descenders were cut, even though the buttons themselves were
        // measured wide enough.  With zero control padding the label
        // gets the whole button, and the padding below is real air.
        if (b.Padding != Padding.Empty) b.Padding = Padding.Empty;
        b.AutoSize = false;
        var text = MeasureText(b, b.Text);
        // MinimumSize is authored in logical units like padding.
        // Honour it here: WinForms enforces it AFTER SetBounds, so a
        // row that measured smaller placed the button at the right
        // edge and the enforced size ran off the window (installer
        // Install cut off, 2.0 on real Windows).
        int width = Math.Max(text.Width + padding.Horizontal + Px(b, 8),
            Px(b, b.MinimumSize.Width));
        int height = Math.Max(Math.Max(text.Height, LineHeight(b)) + padding.Vertical + Px(b, 4),
            Px(b, b.MinimumSize.Height));
        if (maxWidth > 0 && width > maxWidth)
            return new Size(Math.Max(1, maxWidth),
                Math.Max(height,
                    MeasureHeight(b, b.Text, Math.Max(1, maxWidth - padding.Horizontal))
                    + padding.Vertical));
        return new Size(width, height);
    }

    /// A label in a row: one line if it fits, otherwise the full row
    /// width with its real wrapped height (a long status or hint takes
    /// its own line instead of clipping).
    public static Size LabelSize(Label label, int maxWidth)
    {
        label.AutoSize = false;
        int width = Math.Clamp(
            MeasureText(label, label.Text).Width + label.Padding.Horizontal + Px(label, 6),
            1, Math.Max(1, maxWidth));
        return new Size(width, MeasureHeight(label, label.Text, width));
    }

    /// Padding authored in logical units, applied at the real DPI when
    /// the handle exists and again if the window moves monitors.  For
    /// the docked notes/panels in dialogs, whose 16px would otherwise
    /// be a 96-DPI margin on a 200% screen.
    public static void LogicalPadding(Control c, Padding logical)
    {
        void Apply()
        {
            var padding = Scale(c, logical);
            if (c.Padding != padding) c.Padding = padding;
        }
        Apply();
        c.HandleCreated += (_, _) => Apply();
        c.DpiChangedAfterParent += (_, _) => Apply();
    }

    /// A docked control's height in logical units (a thumbnail, a
    /// progress bar), at the real DPI.
    public static void LogicalHeight(Control c, int logical)
    {
        void Apply() => c.Height = Px(c, logical);
        Apply();
        c.HandleCreated += (_, _) => Apply();
        c.DpiChangedAfterParent += (_, _) => Apply();
    }

    /// A split authored in logical units, applied once on Shown --
    /// after Ui.Window has given the dialog its real device size, so
    /// the distance is never clamped against the unscaled window.
    /// Only once: after that the splitter is the user's.
    public static void LogicalSplit(SplitContainer split, int distance, int min1, int min2)
    {
        bool applied = false;
        void Apply()
        {
            if (applied || split.Width <= 0) return;
            applied = true;
            split.Panel1MinSize = Math.Min(Px(split, min1), split.Width / 3);
            split.Panel2MinSize = Math.Min(Px(split, min2), split.Width / 3);
            split.SplitterDistance = Math.Clamp(Px(split, distance), split.Panel1MinSize,
                Math.Max(split.Panel1MinSize,
                    split.Width - split.Panel2MinSize - split.SplitterWidth));
        }
        void Hook()
        {
            if (split.FindForm() is { } form) form.Shown += (_, _) => Apply();
        }
        split.ParentChanged += (_, _) => Hook();
        Hook();
    }

    /// Combo dropdowns show their longest item in full, even when the
    /// closed box is narrower than the text.
    public static void WireCombo(ComboBox combo)
    {
        combo.IntegralHeight = false;
        combo.DropDown += (_, _) =>
        {
            int widest = combo.Width;
            foreach (var item in combo.Items)
                widest = Math.Max(widest,
                    TextRenderer.MeasureText(item?.ToString() ?? "", combo.Font).Width + Px(combo, 28));
            var work = Screen.FromControl(combo).WorkingArea;
            int boxLeft = combo.RectangleToScreen(combo.ClientRectangle).Left;
            combo.DropDownWidth = LayoutLogic.DropDownWidth(widest, combo.Width,
                boxLeft, work.Left, work.Right);
        };
    }

    /// Keep a form inside its monitor's working area after autoscaling,
    /// and never let a scaled MinimumSize exceed that area.
    public static void ClampToWorkingArea(Form form)
    {
        var work = Screen.FromControl(form).WorkingArea;
        form.MinimumSize = new Size(
            Math.Min(form.MinimumSize.Width, work.Width),
            Math.Min(form.MinimumSize.Height, work.Height));
        var (w, h) = LayoutLogic.ClampToWorkingArea(
            form.Width, form.Height, form.MinimumSize.Width, form.MinimumSize.Height,
            work.Width, work.Height);
        if (w != form.Width || h != form.Height) form.Size = new Size(w, h);
        form.Location = new Point(
            Math.Clamp(form.Left, work.Left, Math.Max(work.Left, work.Right - form.Width)),
            Math.Clamp(form.Top, work.Top, Math.Max(work.Top, work.Bottom - form.Height)));
    }
}

/// An opaque, double-buffered layout host.  Every panel whose children
/// are hand-placed (scroll areas, composer, results, progress, dialogs)
/// is one of these, never transparent: a transparent host does not erase
/// the region a moved or shrunken child vacated.  ResizeRedraw makes a
/// resize repaint the whole host, not only the newly exposed strip.
public class BufferedPanel : Panel
{
    public BufferedPanel()
    {
        DoubleBuffered = true;
        BackColor = Theme.Bg;
        SetStyle(ControlStyles.ResizeRedraw, true);
        // Scroll areas are these panels, so this is where the white
        // scrollbar down the side of a dark window goes away.
        Theme.DarkScrollbars(this);
    }
}

/// A scroll area that really scrolls (panhead2016, 2026-12-14, on his
/// dad's PC: "You can't scroll on the right side where the history
/// is").  Reproduced in Wine with six result cards: no scrollbar at
/// all and the wheel did nothing.  Two separate causes, both fixed
/// here and in WheelRouting below:
///
///   1. LayoutRight suspended layout on every host and resumed with
///      ResumeLayout(false) -- "do not perform layout" -- so
///      ScrollableControl never adjusted its scrollbars to the new
///      AutoScrollMinSize.  The composer, never suspended, scrolled
///      fine; the results range stayed whatever it had been.
///      SyncScrollbars performs that one layout pass explicitly and
///      then puts the scroll position back exactly where the caller
///      wanted it, so syncing can never jump the view either.
///   2. A wheel notch over a card, picture or button is delivered to
///      that child (or to the focused control), and no child here
///      forwards it to the scroll area around it.
public sealed class PanScrollPanel : BufferedPanel
{
    public PanScrollPanel() => AutoScroll = true;

    // The main window's two panels draw their own scrollbar (G1): the
    // native one was a pale bar down a cast-iron window on real
    // Windows, whatever dark theme it was asked for.  Custom mode is
    // one content child, offset by hand, with the mockup's thin
    // #5C4D3D thumb in the right margin -- draggable, clickable, and
    // wheeled by the same routing as before.  Dialogs keep the native
    // AutoScroll their docked children were laid out for.
    private bool _custom;
    private int _contentHeight;
    private int _y;
    private bool _dragging;
    private int _dragOffset;

    /// The custom-bar offset actually changed (2.2.4): the one
    /// signal a lazy content builder needs, raised once per real
    /// move, never per layout pass.
    public event EventHandler? Scrolled;

    public void UseCustomBar()
    {
        _custom = true;
        AutoScroll = false;
    }

    public int ScrollY => _custom ? _y : -AutoScrollPosition.Y;

    /// The real content height: what the hand layout declared, or
    /// what docked children add up to in a dialog.
    // Custom mode never touches AutoScrollMinSize: setting it flips
    // AutoScroll back on and the native pale bar returns (Wine QA).
    public void SetContentHeight(int h) => _contentHeight = h;
    public int ContentHeight => _custom
        ? Math.Max(_contentHeight, ClientSize.Height)
        : Math.Max(AutoScrollMinSize.Height, DisplayRectangle.Height);

    public void ScrollTo(int y)
    {
        if (!_custom)
        {
            AutoScrollPosition = new Point(0,
                LayoutLogic.ClampScroll(y, ContentHeight, ClientSize.Height));
            return;
        }
        int next = LayoutLogic.ClampScroll(y, ContentHeight, ClientSize.Height);
        bool moved = next != _y;
        _y = next;
        if (Controls.Count > 0 && Controls[0].Top != -_y) Controls[0].Top = -_y;
        // Moving the content child repaints what it uncovers by
        // itself; the panel's own paint is only the thumb in the
        // right margin, so only that strip is invalidated here
        // (2.2.4) -- a whole-panel invalidate per wheel notch was
        // repaint work no pixel ever showed.
        if (moved)
        {
            InvalidateBar();
            Scrolled?.Invoke(this, EventArgs.Empty);
        }
    }

    /// The custom bar's strip: the only part of this panel the
    /// panel itself paints (its content child covers the rest).
    private void InvalidateBar()
    {
        int strip = Ui.Px(this, 14);
        Invalidate(new Rectangle(Math.Max(0, Width - strip), 0, strip, Height));
    }

    /// Make the scrollbar match the content just laid out, keeping
    /// `y` (clamped to the new range).  Call after any pass that
    /// changed the content height, suspended or not.
    public void SyncScrollbars(int y)
    {
        if (!_custom && IsHandleCreated && !IsDisposed) PerformLayout();
        ScrollTo(y);
        // A content-height change resizes the thumb even when the
        // offset stands still; ScrollTo alone would leave the old
        // thumb painted.
        if (_custom) InvalidateBar();
    }

    internal bool Wheel(int delta)
    {
        int y = LayoutLogic.WheelScrollY(ScrollY, delta,
            SystemInformation.MouseWheelScrollLines, Ui.Px(this, 20),
            ContentHeight, ClientSize.Height);
        if (y == ScrollY) return ContentHeight > ClientSize.Height;
        ScrollTo(y);
        return true;
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        if (Wheel(e.Delta)) { ((HandledMouseEventArgs)e).Handled = true; return; }
        base.OnMouseWheel(e);
    }

    // Tabbing to a control below the fold scrolls it into view, the
    // one thing native AutoScroll did for free.  Enter fires for the
    // panel when focus lands anywhere inside it.
    protected override void OnEnter(EventArgs e)
    {
        base.OnEnter(e);
        if (!_custom) return;
        Control? focused = FindForm();
        while (focused is ContainerControl c && c.ActiveControl != null) focused = c.ActiveControl;
        if (focused == null || focused == this || !Contains(focused)) return;
        int top = focused.Top, height = focused.Height;
        for (var p = focused.Parent; p != null && p != this; p = p.Parent) top += p.Top;
        top += _y;   // content coordinates, before the offset
        if (top < _y) ScrollTo(Math.Max(0, top - Ui.Px(this, 8)));
        else if (top + height > _y + ClientSize.Height)
            ScrollTo(top + height - ClientSize.Height + Ui.Px(this, 8));
    }

    private Rectangle Thumb()
    {
        int track = ClientSize.Height - Ui.Px(this, 8);
        int h = Math.Clamp((int)((long)track * ClientSize.Height / Math.Max(1, ContentHeight)),
            Ui.Px(this, 24), track);
        int range = Math.Max(1, ContentHeight - ClientSize.Height);
        int y = Ui.Px(this, 4) + (int)((long)(track - h) * _y / range);
        return new Rectangle(Width - Ui.Px(this, 7), y, Ui.Px(this, 4), h);
    }

    private bool BarShown => _custom && ContentHeight > ClientSize.Height + 1;

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (BarShown && e.Button == MouseButtons.Left && e.X >= Width - Ui.Px(this, 14))
        {
            var thumb = Thumb();
            if (e.Y >= thumb.Y && e.Y <= thumb.Bottom)
            { _dragging = true; _dragOffset = e.Y - thumb.Y; Capture = true; }
            else ScrollTo(_y + (e.Y < thumb.Y ? -ClientSize.Height : ClientSize.Height) * 9 / 10);
            return;
        }
        base.OnMouseDown(e);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_dragging)
        {
            int track = ClientSize.Height - Ui.Px(this, 8);
            int h = Thumb().Height;
            int range = Math.Max(1, ContentHeight - ClientSize.Height);
            int y = e.Y - _dragOffset - Ui.Px(this, 4);
            ScrollTo(track <= h ? 0 : (int)((long)y * range / (track - h)));
            return;
        }
        base.OnMouseMove(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (_dragging) { _dragging = false; Capture = false; return; }
        base.OnMouseUp(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (!BarShown) return;
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var thumb = Thumb();
        PanPaint.Surface(e.Graphics, thumb, thumb.Width / 2f,
            _dragging ? Theme.AccentText : E1.Scroll, null);
    }
}

/// Wheel-over-anything scrolling for one form.  WM_MOUSEWHEEL goes to
/// the control under the pointer on modern Windows and to the focused
/// control on older settings; either way a result card's picture or
/// Delete button simply eats it, which is half of panhead2016's "can't
/// scroll on the right side".  This filter sees the message first,
/// finds the PanScrollPanel actually under the pointer, and scrolls
/// that -- no click first, no focus change, the prompt keeps its
/// caret while the results move.
///
/// Controls that scroll themselves keep the wheel: a multiline text
/// box (the prompt), a list, the queue grid, an open dropdown.  A
/// closed combo or number field does not: wheeling past the model
/// picker must scroll the composer, never change the model.  Only
/// messages aimed at this form are touched, so a modal History dialog
/// over the results can never scroll the window behind it.
public static class WheelRouting
{
    private static readonly ConditionalWeakTable<Form, object> Attached = new();

    public static void Attach(Form form)
    {
        if (Attached.TryGetValue(form, out _)) return;
        var filter = new Filter(form);
        Attached.Add(form, filter);
        Application.AddMessageFilter(filter);
        form.FormClosed += (_, _) => Application.RemoveMessageFilter(filter);
    }

    private sealed class Filter : IMessageFilter
    {
        private const int WmMouseWheel = 0x020A;
        private readonly Form _form;
        internal Filter(Form form) => _form = form;

        public bool PreFilterMessage(ref Message m)
        {
            if (m.Msg != WmMouseWheel || _form.IsDisposed || !_form.Visible) return false;
            var target = Control.FromHandle(m.HWnd) ?? Control.FromChildHandle(m.HWnd);
            if (target != null ? target.FindForm() != _form : Form.ActiveForm != _form)
                return false;
            // LParam is the pointer in screen pixels (signed, so a
            // monitor left of the primary works); the delta is the
            // signed high word of WParam.
            long l = m.LParam.ToInt64();
            var screen = new Point((short)(l & 0xFFFF), (short)((l >> 16) & 0xFFFF));
            int delta = (short)((m.WParam.ToInt64() >> 16) & 0xFFFF);
            if (delta == 0) return false;
            var under = Deepest(_form, screen);
            for (var c = under; c != null && c != _form; c = c.Parent)
            {
                if (c is ListBox or DataGridView
                    || c is TextBox { Multiline: true }
                    || c is ComboBox { DroppedDown: true })
                    return false;   // it scrolls itself; leave it alone
                if (c is PanScrollPanel panel) return panel.Wheel(delta);
            }
            return false;
        }

        private static Control Deepest(Control parent, Point screen)
        {
            var point = parent.PointToClient(screen);
            foreach (Control child in parent.Controls)   // first is topmost
                if (child.Visible && child.Bounds.Contains(point))
                    return Deepest(child, screen);
            return parent;
        }
    }
}

/// A label whose height is measured from its wrapped text whenever its
/// width, text, font, padding or DPI changes.  Dock=Fill and AutoSize
/// labels keep WinForms' own behaviour; a label in a RowPanel is capped
/// and measured by the row (Ui.LabelSize).
public class ResponsiveLabel : Label
{
    private bool _fitting;
    /// Bounds a hand layout gave it, exactly.  A measured height is
    /// a line plus breathing room, which is taller than the slot a
    /// field label was given -- so the transparent label grew over
    /// the box under it and erased its top border (Attempts, Seed
    /// and Resolution on real Windows, 2026-12-17).  Hand-sized
    /// labels never re-measure themselves.
    public bool HandSized;

    public ResponsiveLabel() => UseMnemonic = false;

    public void FitHeight()
    {
        if (HandSized || _fitting || AutoSize || Dock == DockStyle.Fill || Width <= 0) return;
        _fitting = true;
        try { Height = Ui.MeasureHeight(this, Text, Width); }
        finally { _fitting = false; }
    }

    protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); FitHeight(); }
    protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); FitHeight(); }
    protected override void OnPaddingChanged(EventArgs e) { base.OnPaddingChanged(e); FitHeight(); }
    protected override void OnResize(EventArgs e) { base.OnResize(e); FitHeight(); }
    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        FitHeight();
    }
}

/// Same measured-height rule for checkboxes: licence and pack text wraps
/// beside the glyph and is always fully readable.  Painted by hand
/// (NativeApi.cs design system) instead of the system theme's white
/// box: an inset square that fills amber with a dark tick.  The
/// text is painted into exactly the rectangle FitHeight measured --
/// the same 26 logical px reserved for the box -- and clicking,
/// Space and CheckedChanged are still the native CheckBox's.
public class ResponsiveCheckBox : CheckBox
{
    private bool _fitting;
    private readonly PanInteraction _state;

    public ResponsiveCheckBox()
    {
        UseMnemonic = false;
        Cursor = Cursors.Hand;
        SetStyle(PanPaint.Painted, true);
        DoubleBuffered = true;
        _state = new PanInteraction(this);
    }

    protected override void OnCheckedChanged(EventArgs e) { base.OnCheckedChanged(e); Invalidate(); }
    protected override void OnCheckStateChanged(EventArgs e) { base.OnCheckStateChanged(e); Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        PanPaint.FillExact(g, ClientRectangle,
            BackColor.A > 0 ? BackColor : PanPaint.Backdrop(this));
        int Px(int v) => Ui.Px(this, v);
        int box = Px(18);
        var square = new Rectangle(Padding.Left,
            Padding.Top + Math.Max(0, (Ui.LineHeight(this) - box) / 2), box, box);
        bool on = CheckState != CheckState.Unchecked;
        PanPaint.Surface(g, square, PanPaint.Scale(this, 5f),
            !Enabled ? (on ? Color.FromArgb(80, 60, 38) : PanPaint.DisabledFill)
                : on ? (_state.Hover ? PanPaint.PrimaryHover : PanPaint.Primary)
                : _state.Hover ? Theme.Surface : Theme.Field,
            !Enabled ? PanPaint.DisabledLine
                : on ? PanPaint.PrimaryLine
                : _state.Hover ? PanPaint.HoverLine : Theme.Line,
            Math.Max(1f, PanPaint.Scale(this, 1f)));
        if (CheckState == CheckState.Checked)
            PanIcons.Draw(g, "check",
                new Rectangle(square.X + Px(2), square.Y + Px(2), box - Px(4), box - Px(4)),
                Enabled ? E1.OnAccent : PanPaint.DisabledText, Math.Max(1.4f, PanPaint.Scale(this, 1.9f)));
        else if (CheckState == CheckState.Indeterminate)
        {
            using var dash = new Pen(Enabled ? E1.OnAccent : PanPaint.DisabledText,
                Math.Max(1.5f, PanPaint.Scale(this, 2f)))
                { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawLine(dash, square.X + Px(5), square.Y + box / 2f,
                square.Right - Px(5), square.Y + box / 2f);
        }
        if (Focused && ShowFocusCues)
        {
            int ring = Px(3);
            using var path = PanPaint.Path(new RectangleF(square.X - ring, square.Y - ring,
                box + ring * 2, box + ring * 2), PanPaint.Scale(this, 7f));
            using var pen = new Pen(Theme.Accent, Math.Max(1f, PanPaint.Scale(this, 1.5f)));
            g.DrawPath(pen, path);
        }
        int x = Padding.Left + Px(26);
        TextRenderer.DrawText(g, Text, Font,
            new Rectangle(x, Padding.Top, Math.Max(1, Width - x - Padding.Right),
                Math.Max(1, Height - Padding.Vertical)),
            Enabled ? ForeColor : PanPaint.DisabledText,
            TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | PanPaint.Align(TextAlign));
    }

    public void FitHeight()
    {
        if (_fitting || AutoSize || Dock == DockStyle.Fill || Width <= 0) return;
        _fitting = true;
        try { Height = Math.Max(Ui.Px(this, 24), Ui.MeasureHeight(this, Text, Width, Ui.Px(this, 26))); }
        finally { _fitting = false; }
    }

    protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); FitHeight(); }
    protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); FitHeight(); }
    protected override void OnResize(EventArgs e) { base.OnResize(e); FitHeight(); }
    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        FitHeight();
    }
}

/// One wrapping row of buttons, chips, labels and track bars, laid out
/// by LayoutLogic.WrapRows and nothing else.  This is the only row in
/// the program; FlowLayoutPanel is gone (see the history at the top).
///
/// Two ways to own one, never both:
///   * Hand-placed (the default, Dock=None, AutoSize=false): the
///     owner's layout pass calls LayoutAt(width), gets the real
///     height, and sets the bounds itself.  RelayoutRequested is
///     called when a child's text or visibility changes, so the owner
///     can run that pass again.
///   * Docked Top/Bottom (dialog footers, a result card's actions):
///     the parent's dock layout gives it the width, and on resize it
///     lays its children out at that width and sets its own height.
///     The height write is guarded, so the resize it causes cannot
///     feed back into another layout; a docked top/bottom width does
///     not depend on the row's height, so one pass always settles.
///
/// Gaps and LogicalPadding are 96-DPI logical units, scaled through
/// Ui.Px at layout time.  Control.Padding is deliberately left at
/// zero: WinForms would use it for docked children, and this row has
/// none -- its children are hand-placed inside LogicalPadding.
public sealed class RowPanel : Panel
{
    public bool AlignRight { get; set; }
    public Padding LogicalPadding { get; set; }

    /// Hand-placed rows only: a child changed, run the owner's layout.
    public Action? RelayoutRequested { get; set; }

    // A TrackBar's authored Width is logical units (170, 120, 360 in
    // the dialogs); captured when it joins the row, scaled per layout.
    // Text/combo fields and the skillet mark get the same treatment:
    // WinForms preferred sizes are unscaled guesses, and at 200% a
    // 380-unit search box must not stay 380 device pixels.
    private readonly Dictionary<Control, int> _logicalWidths = new();
    private readonly Dictionary<Control, Size> _logicalSizes = new();
    private bool _layingOut;

    public RowPanel()
    {
        Dock = DockStyle.None;
        AutoSize = false;
        BackColor = Color.Transparent;
        Margin = new Padding(0);
        Padding = new Padding(0);
    }

    private List<(Control Control, int W, int H, bool Visible)> Items(int inner)
    {
        var items = new List<(Control, int, int, bool)>();
        foreach (Control c in Controls)
        {
            if (!c.Visible) { items.Add((c, 0, 0, false)); continue; }
            switch (c)
            {
                case Button b:
                    var button = Ui.ButtonSize(b, inner);
                    items.Add((c, button.Width, button.Height, true));
                    break;
                case Label l when string.IsNullOrEmpty(l.Text):
                    items.Add((c, 0, 0, false)); // an empty status takes no room
                    break;
                case Label l:
                    var label = Ui.LabelSize(l, inner);
                    items.Add((c, label.Width, label.Height, true));
                    break;
                case TrackBar t:
                    t.AutoSize = false; // or WinForms snaps the height back
                    items.Add((c, Math.Min(inner, Ui.Px(this, _logicalWidths.GetValueOrDefault(t, 160))),
                        Ui.Px(this, 36), true));
                    break;
                case TextBoxBase or ComboBox:
                    items.Add((c,
                        Math.Min(inner, Ui.Px(this,
                            _logicalSizes.TryGetValue(c, out var field) ? field.Width : 180)),
                        Ui.FieldHeight(c), true));
                    break;
                case PanMark:
                    var mark = _logicalSizes.TryGetValue(c, out var authored)
                        ? authored : new Size(34, 34);
                    items.Add((c, Math.Min(inner, Ui.Px(this, mark.Width)),
                        Ui.Px(this, mark.Height), true));
                    break;
                default:
                    var size = c.GetPreferredSize(new Size(inner, 0));
                    items.Add((c, Math.Clamp(size.Width, 1, inner), Math.Max(1, size.Height), true));
                    break;
            }
        }
        return items;
    }

    /// Width on one line, padding included; 0 when nothing is visible.
    public int NaturalWidth()
    {
        var items = Items(1_000_000);
        int natural = LayoutLogic.NaturalWidth(
            items.Select(i => (i.W, i.H, i.Visible)).ToList(), Ui.Px(this, 8));
        return natural == 0 ? 0 : natural + Ui.Scale(this, LogicalPadding).Horizontal;
    }

    /// Place every child at this width and return the height the row
    /// needs, padding included (0 when nothing is visible).  Does not
    /// set this panel's own bounds: the owner (or the dock) does that.
    public int LayoutAt(int width)
    {
        if (_layingOut) return Height;
        _layingOut = true;
        try
        {
            var pad = Ui.Scale(this, LogicalPadding);
            int inner = Math.Max(1, width - pad.Horizontal);
            var items = Items(inner);
            var (places, height) = LayoutLogic.WrapRows(
                items.Select(i => (i.W, i.H, i.Visible)).ToList(), inner,
                Ui.Px(this, 8), Ui.Px(this, 6), AlignRight);
            for (int i = 0; i < items.Count; i++)
                items[i].Control.SetBounds(
                    pad.Left + places[i].X, pad.Top + places[i].Y, places[i].W, places[i].H);
            return height == 0 ? 0 : height + pad.Vertical;
        }
        finally { _layingOut = false; }
    }

    private void LayoutDocked()
    {
        if (_layingOut || Parent == null || Width <= 0
            || Dock is not (DockStyle.Top or DockStyle.Bottom)) return;
        int height = LayoutAt(Width);
        if (height != Height)
        {
            _layingOut = true; // the resize this causes must not re-enter
            try { Height = height; }
            finally { _layingOut = false; }
        }
        // Children may have moved even when the row height did not; this
        // row is transparent (it sits on cards and footers), so its
        // parent is what must erase the vacated pixels.
        if (Parent != null) Ui.Repaint(Parent);
    }

    private void ChildTextChanged(object? sender, EventArgs e)
    {
        // Typing in a search box or picking a combo item changes no
        // geometry.  Relayouting here is exactly the kind of
        // every-letter churn this layout system exists to avoid.
        if (sender is TextBoxBase or ComboBox) return;
        ChildChanged(sender, e);
    }

    private void ChildChanged(object? sender, EventArgs e)
    {
        if (_layingOut) return;
        if (Dock == DockStyle.None) RelayoutRequested?.Invoke();
        else LayoutDocked();
    }

    protected override void OnControlAdded(ControlEventArgs e)
    {
        base.OnControlAdded(e);
        if (e.Control is not { } c) return;
        if (c is TrackBar) _logicalWidths[c] = c.Width;
        if (c is TextBoxBase or ComboBox or PanMark) _logicalSizes[c] = c.Size;
        // A status that fills in, a Download button that becomes
        // "Verify exact size / resume", a Cancel that appears: the row
        // re-wraps itself instead of keeping stale bounds.
        c.TextChanged += ChildTextChanged;
        c.VisibleChanged += ChildChanged;
        c.FontChanged += ChildChanged;
        LayoutDocked();
    }

    protected override void OnControlRemoved(ControlEventArgs e)
    {
        base.OnControlRemoved(e);
        if (e.Control is not { } c) return;
        c.TextChanged -= ChildTextChanged;
        c.VisibleChanged -= ChildChanged;
        c.FontChanged -= ChildChanged;
        _logicalWidths.Remove(c);
        _logicalSizes.Remove(c);
        LayoutDocked();
    }

    protected override void OnResize(EventArgs e) { base.OnResize(e); LayoutDocked(); }
    protected override void OnParentChanged(EventArgs e) { base.OnParentChanged(e); LayoutDocked(); }
    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); LayoutDocked(); }
    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        LayoutDocked();
    }
}
