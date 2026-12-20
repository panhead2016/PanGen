using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Media;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Forms;

namespace LocalGenerator;

/// PanGen 2.0 motion switch.  Hover and press are colour only
/// everywhere -- no lift, offset, scale or hover timer ever moves a
/// control or its paint (real Windows, 2026-12-17: the lift clipped
/// top borders and jumped labels).  The switch rules the Complete!
/// banner fade.
public static class PanMotion
{
    public static bool Enabled = true;
    public static bool Sound = true;
}

public sealed class PanToggle : Button
{
    private bool _on = true;
    public bool On { get => _on; set { if (_on != value) { _on = value; Invalidate(); OnChanged?.Invoke(this, EventArgs.Empty); } } }
    public event EventHandler? OnChanged;
    public PanToggle(string text)
    {
        Text = text; Font = Theme.Font(10.5f, bold: true); AutoSize = false;
        BackColor = Theme.Surface; ForeColor = Theme.Text; Cursor = Cursors.Hand;
        FlatStyle = FlatStyle.Flat; FlatAppearance.BorderSize = 0;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        DoubleBuffered = true;
        Click += (_, _) => On = !On;
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
        PanPaint.FillBackdrop(g, this);
        PanPaint.Surface(g, ClientRectangle, PanPaint.Scale(this, 12f), Theme.Surface, Theme.Line, 1f);
        int px = PanPaint.Px(this, 14);
        TextRenderer.DrawText(g, Text, Font, new Rectangle(px, 0, Width - px * 2 - PanPaint.Px(this, 58), Height), Theme.Text,
            TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        int w = PanPaint.Px(this, 50), h = PanPaint.Px(this, 28);
        var track = new Rectangle(Width - px - w, (Height - h) / 2, w, h);
        PanPaint.Surface(g, track, h / 2f, _on ? PanPaint.Primary : Theme.Surface, _on ? PanPaint.PrimaryLine : Theme.Line, 1f);
        int d = h - PanPaint.Px(this, 6);
        using var brush = new SolidBrush(Theme.Text);
        g.FillEllipse(brush, _on ? track.Right - d - PanPaint.Px(this, 3) : track.X + PanPaint.Px(this, 3), track.Y + (h - d) / 2, d, d);
        if (Focused && ShowFocusCues) PanPaint.FocusRing(g, this, PanPaint.Scale(this, 12f), Theme.Accent);
    }
}

/// Desktop checkbox (D2): a real square tick box, not a phone
/// switch. Same On/OnChanged surface as PanToggle so routing code
/// is unchanged; only the affordance is desktop.
public sealed class PanCheckBox : Button
{
    private bool _on;
    public bool On { get => _on; set { if (_on != value) { _on = value; Invalidate(); OnChanged?.Invoke(this, EventArgs.Empty); } } }
    public event EventHandler? OnChanged;
    public PanCheckBox(string text)
    {
        Text = text; Font = Theme.Font(10f, bold: true); AutoSize = false;
        BackColor = Theme.Surface; ForeColor = Theme.Text; Cursor = Cursors.Hand;
        FlatStyle = FlatStyle.Flat; FlatAppearance.BorderSize = 0;
        Padding = new Padding(34, 6, 10, 6);
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        DoubleBuffered = true;
        Click += (_, _) => On = !On;
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
        PanPaint.FillBackdrop(g, this);
        bool card = Height >= PanPaint.Px(this, 30);
        if (card)
            PanPaint.Surface(g, ClientRectangle, PanPaint.Scale(this, 6f), Theme.Surface, Theme.Line,
                Math.Max(1f, PanPaint.Scale(this, 1f)));
        int box = PanPaint.Px(this, 18);
        var rect = new Rectangle(PanPaint.Px(this, card ? 13 : 6), (Height - box) / 2, box, box);
        PanPaint.Surface(g, rect, PanPaint.Scale(this, 4f),
            _on ? PanPaint.Primary : Theme.Surface,
            _on ? Theme.Accent : Theme.Line, Math.Max(1f, PanPaint.Scale(this, 1f)));
        if (_on)
        {
            using var pen = new Pen(E1.OnAccent, Math.Max(1.6f, PanPaint.Scale(this, 2f)));
            pen.StartCap = pen.EndCap = LineCap.Round; pen.LineJoin = LineJoin.Round;
            g.DrawLines(pen, new[]
            {
                new PointF(rect.X + box * 0.24f, rect.Y + box * 0.54f),
                new PointF(rect.X + box * 0.43f, rect.Y + box * 0.72f),
                new PointF(rect.X + box * 0.78f, rect.Y + box * 0.30f),
            });
        }
        int x = rect.Right + PanPaint.Px(this, 9);
        TextRenderer.DrawText(g, Text, Font,
            new Rectangle(x, 0, Math.Max(1, Width - x - PanPaint.Px(this, 4)), Height),
            Theme.Text, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        if (Focused && ShowFocusCues) PanPaint.FocusRing(g, this, PanPaint.Scale(this, 6f), Theme.Accent);
    }
}

/// E1 toolbar / primary button: plain text, no icon glyphs (the
/// Output folder button keeps the mockup's little folder); hover
/// and press change colour only, nothing moves.
public sealed class PanPlayButton : Button
{
    private readonly string _icon;
    private bool _hover, _pressed;
    public bool Active;
    public bool Primary;
    /// The installer's Install sets this (2.2.5): a disabled
    /// primary there must LOOK disabled -- greyed like every other
    /// disabled button -- never painted in the live amber.  The
    /// main window's Generate leaves it off: its disabled look is
    /// the approved mockup's (E1.GenerateOff, "readable, not
    /// vanished" mid-job), and this fixes the installer only.
    public bool GrayWhenDisabled;
    /// The amber-outlined Output folder button.
    public bool AmberOutline;
    public PanPlayButton(string text, string icon)
    {
        Text = text; _icon = icon; Font = Theme.Font(10.5f, bold: true);
        BackColor = Theme.Panel; ForeColor = Theme.Text; Cursor = Cursors.Hand;
        FlatStyle = FlatStyle.Flat; FlatAppearance.BorderSize = 0; AutoSize = false;
        TextAlign = ContentAlignment.MiddleCenter;
        Padding = new Padding(16, 8, 16, 8);
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        DoubleBuffered = true;
        MouseEnter += (_, _) => { _hover = true; Invalidate(); };
        MouseLeave += (_, _) => { _hover = false; _pressed = false; Invalidate(); };
        MouseDown += (_, _) => { _pressed = true; Invalidate(); };
        MouseUp += (_, _) => { _pressed = false; Invalidate(); };
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
        PanPaint.FillBackdrop(g, this);
        var bounds = ClientRectangle;
        float radius = PanPaint.Scale(this, Primary ? 8f : 7f);
        if (Primary)
        {
            if (!Enabled && GrayWhenDisabled)
            {
                // Greyed, like the plain branch below: the theme's
                // disabled fill, line and text.  A dead button
                // painted live is how the 2.2.5 renumber refusal
                // hid from the person it was refusing.
                PanPaint.Surface(g, bounds, radius, PanPaint.DisabledFill,
                    PanPaint.DisabledLine, Math.Max(1f, PanPaint.Scale(this, 1f)));
                TextRenderer.DrawText(g, Text, Font, bounds,
                    PanPaint.DisabledText,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            }
            else
            {
                Color fill = !Enabled ? E1.GenerateOff
                    : _pressed ? E1.GeneratePressed : _hover ? E1.GenerateHover : E1.Generate;
                PanPaint.Surface(g, bounds, radius, fill, null);
                TextRenderer.DrawText(g, Text, Font, bounds,
                    E1.GenerateOffText,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            }
        }
        else if (AmberOutline)
        {
            PanPaint.Surface(g, bounds, radius,
                _pressed ? Theme.Surface : Theme.Surface2, Theme.Accent,
                Math.Max(1f, PanPaint.Scale(this, 1.5f)));
            // The mockup's folder glyph, at its place: centre x=44
            // design, 38 wide (22/19 logical).
            int w = PanPaint.Px(this, 19), h = (int)(w * 0.74f);
            int x = PanPaint.Px(this, 22) - w / 2, y = (Height - h) / 2;
            using var pen = new Pen(Theme.AccentText, Math.Max(1.2f, PanPaint.Scale(this, 1.5f)))
                { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            int tab = PanPaint.Px(this, 3);
            using (var path = PanPaint.Path(new RectangleF(x, y + tab, w, h - tab), PanPaint.Scale(this, 2.5f)))
                g.DrawPath(pen, path);
            g.DrawLines(pen, new[]
            {
                new PointF(x + 1, y + tab), new PointF(x + 1, y),
                new PointF(x + w * 0.42f, y), new PointF(x + w * 0.52f, y + tab),
            });
            int tx = PanPaint.Px(this, 41);
            TextRenderer.DrawText(g, Text, Font,
                new Rectangle(tx, 0, Math.Max(1, Width - tx), Height), Theme.Text,
                TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        }
        else
        {
            PanPaint.Surface(g, bounds, radius,
                !Enabled ? PanPaint.DisabledFill : _pressed ? Theme.Surface : _hover ? Theme.Surface : PanPaint.Backdrop(this),
                Theme.Line, Math.Max(1f, PanPaint.Scale(this, 1f)));
            TextRenderer.DrawText(g, Text, Font, bounds,
                Enabled ? Theme.Text : PanPaint.DisabledText,
                TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        }
        if (Focused && ShowFocusCues) PanPaint.FocusRing(g, this, radius, Theme.Accent);
    }
}

public sealed class PanProgressTile : Control
{
    public double Percent;
    public string Label = "Generating…";
    public bool Queued;
    private bool _hover;
    public PanProgressTile()
    {
        BackColor = Theme.Panel; DoubleBuffered = true;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        // No children, so plain enter/leave is the whole tile here.
        MouseEnter += (_, _) => { _hover = true; Invalidate(); };
        MouseLeave += (_, _) => { _hover = false; Invalidate(); };
    }
    public void Set(double percent, string label)
    {
        Percent = Math.Clamp(percent, 0, 100); Label = label; Invalidate();
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
        PanPaint.FillBackdrop(g, this);
        // The result tiles' H1 hover (surface + amber border, colour
        // only); the percent, bar and words are painted exactly as
        // at rest, and a running tile already wore the amber border.
        PanPaint.Surface(g, ClientRectangle, PanPaint.Scale(this, 9f), _hover ? Theme.Surface2 : Theme.Surface, _hover || !Queued ? Theme.Accent : Theme.Line, Math.Max(1f, PanPaint.Scale(this, 1.5f)));
        using var big = E1.Unit(this) is { } u ? Theme.FontPx((float)(20 * u), bold: true) : Theme.Font(16f, bold: true);
        using var small = E1.Unit(this) is { } u2 ? Theme.FontPx((float)(13 * u2)) : Theme.Font(9.5f);
        string head = Queued ? "Queued" : $"{Percent:0}%";
        TextRenderer.DrawText(g, head, big, new Rectangle(0, Height / 2 - PanPaint.Px(this, 34), Width, PanPaint.Px(this, 30)),
            Theme.Text, TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPrefix);
        int bw = Math.Max(10, Width - PanPaint.Px(this, 36));
        var bar = new Rectangle((Width - bw) / 2, Height / 2 + PanPaint.Px(this, 2), bw, PanPaint.Px(this, 7));
        PanPaint.Surface(g, bar, bar.Height / 2f, Theme.Field, null);
        if (!Queued && Percent > 0)
            PanPaint.Surface(g, new Rectangle(bar.X, bar.Y, Math.Max(bar.Height, (int)(bar.Width * Percent / 100)), bar.Height), bar.Height / 2f, PanPaint.Primary, null);
        TextRenderer.DrawText(g, Label, small, new Rectangle(PanPaint.Px(this, 8), Height / 2 + PanPaint.Px(this, 16), Width - PanPaint.Px(this, 16), PanPaint.Px(this, 36)),
            Theme.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
    }
}

public static class PanFavorites
{
    public static HashSet<string> Load(string root)
    {
        try
        {
            string path = Path.Combine(root, "app-data", "favorites.json");
            if (!File.Exists(path)) return new();
            return JsonSerializer.Deserialize<List<string>>(File.ReadAllText(path))?.ToHashSet(StringComparer.OrdinalIgnoreCase) ?? new();
        }
        catch { return new(); }
    }
    public static void Save(string root, HashSet<string> favorites)
    {
        try
        {
            string path = Path.Combine(root, "app-data", "favorites.json");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(favorites.OrderBy(x => x).ToList()));
            File.Move(tmp, path, overwrite: true);
        }
        catch { }
    }
}

public static class PanTaskbar
{
    [StructLayout(LayoutKind.Sequential)]
    private struct FlashInfo { public uint Size; public IntPtr Hwnd; public uint Flags; public uint Count; public uint Timeout; }
    [DllImport("user32.dll")] private static extern bool FlashWindowEx(ref FlashInfo info);
    public static void Flash(Form form)
    {
        try
        {
            if (form.IsHandleCreated && !form.ContainsFocus)
            {
                var info = new FlashInfo { Size = (uint)Marshal.SizeOf<FlashInfo>(), Hwnd = form.Handle, Flags = 0x00000002 | 0x0000000C, Count = 3, Timeout = 0 };
                FlashWindowEx(ref info);
            }
        }
        catch { }
    }
    // The chosen completion sizzle, embedded in the exe so Setup, the
    // ZIP and the installed program all carry the same sound.  One
    // player, kept alive while it plays; the Settings toggle rules.
    private static SoundPlayer? _sizzle;
    public static void Sizzle()
    {
        if (!PanMotion.Sound) return;
        try
        {
            if (_sizzle == null)
            {
                using var stream = System.Reflection.Assembly.GetExecutingAssembly()
                    .GetManifestResourceStream("pangen-complete-sizzle.wav");
                if (stream == null) return;
                var memory = new MemoryStream();
                stream.CopyTo(memory);
                memory.Position = 0;
                _sizzle = new SoundPlayer(memory);
                _sizzle.Load();
            }
            _sizzle.Play();
        }
        catch { /* a quiet PC is not a failed generation */ }
    }
}
