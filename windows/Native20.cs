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

/// PanGen 2.0 playful motion. One switch, honoured everywhere; timers
/// are per-control, stop on leave/dispose, and never relayout a parent.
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
        PanPaint.Surface(g, track, h / 2f, _on ? PanPaint.Primary : Theme.Field, _on ? PanPaint.PrimaryLine : Theme.Line, 1f);
        int d = h - PanPaint.Px(this, 6);
        using var brush = new SolidBrush(Color.White);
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
        int box = PanPaint.Px(this, 18);
        var rect = new Rectangle(PanPaint.Px(this, 6), (Height - box) / 2, box, box);
        PanPaint.Surface(g, rect, PanPaint.Scale(this, 4f),
            _on ? PanPaint.Primary : Theme.Field,
            _on ? PanPaint.PrimaryLine : Theme.Line, 1.2f);
        if (_on)
        {
            using var pen = new Pen(Color.White, Math.Max(1.6f, PanPaint.Scale(this, 2f)));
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

/// Toolbar / playful button: icon animates on hover (gear spins, clock
/// winds back, box bounces, skillet wiggles), whole button lifts.
public sealed class PanPlayButton : Button
{
    private readonly string _icon;
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 16 };
    private float _phase;
    private bool _hover, _pressed;
    public bool Active;
    public bool Primary;
    public PanPlayButton(string text, string icon)
    {
        Text = text; _icon = icon; Font = Theme.Font(10.5f, bold: true);
        BackColor = Theme.Panel; ForeColor = Theme.Text; Cursor = Cursors.Hand;
        FlatStyle = FlatStyle.Flat; FlatAppearance.BorderSize = 0; AutoSize = false;
        TextAlign = ContentAlignment.MiddleLeft;
        // Sizing only (Ui.ButtonSize): reserve the painted icon
        // (12 + 22 + 10) plus air, or a row measures text alone and
        // the label is squeezed/cut off (installer Install, 2.0).
        Padding = new Padding(44, 8, 14, 8);
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        DoubleBuffered = true;
        _timer.Tick += (_, _) =>
        {
            _phase += 0.09f;
            if (_phase >= 1f) { _phase = 1f; _timer.Stop(); }
            Invalidate();
        };
        MouseEnter += (_, _) => { _hover = true; if (PanMotion.Enabled) { _phase = 0; _timer.Start(); } Invalidate(); };
        MouseLeave += (_, _) => { _hover = false; _pressed = false; _timer.Stop(); _phase = 0; Invalidate(); };
        MouseDown += (_, _) => { _pressed = true; Invalidate(); };
        MouseUp += (_, _) => { _pressed = false; Invalidate(); };
        Disposed += (_, _) => _timer.Dispose();
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
        PanPaint.FillBackdrop(g, this);
        int lift = PanMotion.Enabled && _hover && !_pressed ? PanPaint.Px(this, 2) : 0;
        var bounds = new Rectangle(0, -lift, Width, Height);
        Color fill = !Enabled ? (Primary ? Color.FromArgb(54, 48, 82) : PanPaint.DisabledFill)
            : Primary ? (_pressed ? PanPaint.PrimaryPressed : _hover ? PanPaint.PrimaryHover : PanPaint.Primary)
            : Active ? Theme.AccentSoft : _hover ? Theme.Surface2 : Theme.Panel;
        PanPaint.Surface(g, bounds, PanPaint.Scale(this, 7f), fill,
            Primary ? PanPaint.PrimaryLine : Active ? PanPaint.AccentLine : fill, 1f);
        int iconSize = PanPaint.Px(this, 22);
        var iconRect = new Rectangle(PanPaint.Px(this, 12), (Height - iconSize) / 2 - lift, iconSize, iconSize);
        float p = PanMotion.Enabled ? _phase : 0;
        var state = g.Save();
        float cx = iconRect.X + iconRect.Width / 2f, cy = iconRect.Y + iconRect.Height / 2f;
        g.TranslateTransform(cx, cy);
        switch (_icon)
        {
            case "settings": g.RotateTransform(180f * p); break;
            case "history": g.RotateTransform(-360f * p); break;
            case "models": g.TranslateTransform(0, -PanPaint.Px(this, 5) * (float)Math.Sin(Math.PI * p)); break;
            case "skillet": g.RotateTransform(14f * (float)Math.Sin(2 * Math.PI * p)); break;
        }
        g.TranslateTransform(-cx, -cy);
        if (_icon != "") PanIcons.Draw(g, _icon == "settings" ? "sliders" : _icon == "models" ? "model" : _icon,
            iconRect, Primary ? Color.White : Active ? Theme.AccentText : Theme.Text, Math.Max(1.4f, PanPaint.Scale(this, 1.7f)));
        g.Restore(state);
        if (_icon == "")
        {
            TextRenderer.DrawText(g, Text, Font, new Rectangle(0, -lift, Width, Height),
                Theme.Text, TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPrefix);
        }
        else
        {
            int x = iconRect.Right + PanPaint.Px(this, 10);
            TextRenderer.DrawText(g, Text, Font, new Rectangle(x, -lift, Math.Max(1, Width - x - PanPaint.Px(this, 8)), Height),
                !Enabled ? PanPaint.DisabledText : Primary ? Color.White : Theme.Text,
                TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        }
        if (Focused && ShowFocusCues) PanPaint.FocusRing(g, this, PanPaint.Scale(this, 7f), Theme.Accent);
    }
}

public sealed class PanProgressTile : Control
{
    public double Percent;
    public string Label = "Generating…";
    public bool Queued;
    public PanProgressTile()
    {
        BackColor = Theme.Panel; DoubleBuffered = true;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }
    public void Set(double percent, string label)
    {
        Percent = Math.Clamp(percent, 0, 100); Label = label; Invalidate();
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
        PanPaint.FillBackdrop(g, this);
        PanPaint.Surface(g, ClientRectangle, PanPaint.Scale(this, 7f), Theme.Surface, Queued ? Theme.Line : PanPaint.AccentLine, 1.5f);
        using var big = Theme.Font(16f, bold: true);
        using var small = Theme.Font(9.5f);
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
    public static void Ding()
    {
        if (!PanMotion.Sound) return;
        try { SystemSounds.Asterisk.Play(); } catch { }
    }
}
