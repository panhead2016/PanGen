using System;
using System.Collections.Generic;

namespace LocalGenerator;

/// WinForms-free layout arithmetic, so the DPI rules are unit-tested on
/// Linux even though actual Windows rendering cannot be.  All hand-laid-out
/// code in this program is authored in 96-DPI logical units and converted
/// through Px at layout time; text heights are never guessed from these
/// numbers — they are measured from the real font at the real width.
public static class LayoutLogic
{
    public const int DesignDpi = 96;

    /// Logical (96 DPI) units to device pixels.  Unknown/zero DPI means 96.
    public static int Px(int deviceDpi, int logical)
    {
        int dpi = deviceDpi > 0 ? deviceDpi : DesignDpi;
        return (int)Math.Round(logical * (double)dpi / DesignDpi);
    }

    /// Width of a centred reading column: use the window, keep margins,
    /// stop at a readable maximum instead of stretching licence text
    /// across a 7680px monitor.
    public static int ContentWidth(int clientWidth, int margin, int maxWidth) =>
        Math.Max(1, Math.Min(maxWidth, clientWidth - 2 * margin));

    public static int ContentLeft(int clientWidth, int margin, int contentWidth) =>
        Math.Max(margin, (clientWidth - contentWidth) / 2);

    /// A window size that never exceeds the working area.  The minimum is
    /// clamped first: on a small/high-DPI screen a scaled MinimumSize must
    /// not make the footer unreachable.
    public static (int W, int H) ClampToWorkingArea(
        int width, int height, int minWidth, int minHeight, int workWidth, int workHeight)
    {
        int w = Math.Clamp(width, Math.Min(minWidth, workWidth), Math.Max(1, workWidth));
        int h = Math.Clamp(height, Math.Min(minHeight, workHeight), Math.Max(1, workHeight));
        return (w, h);
    }

    /// Text measurement can never be trusted blindly: the 2026-12-14
    /// blank Setup came from unbounded measured heights feeding a
    /// manually-bounded column.  A row is at least one real line, never
    /// negative, never enormous, and arithmetic here cannot overflow.
    public static int SaneTextHeight(int measured, int lineHeight, int padding, int breathing)
    {
        int line = Math.Clamp(lineHeight, 1, 512);
        int text = measured <= 0 ? line : Math.Clamp(measured, line, 8192);
        return text + Math.Clamp(padding, 0, 256) + Math.Clamp(breathing, 0, 64);
    }

    /// Stack visible rows from `top`; hidden rows take no room.  Returns
    /// each row's top and the total content height, which is always at
    /// least the last visible child's bottom plus the bottom pad — the
    /// invariant the blank/clipped Setup violated.
    public static (int[] Tops, int Total) Stack(
        IReadOnlyList<(int Height, int Gap, bool Visible)> rows, int top, int bottomPad)
    {
        var tops = new int[rows.Count];
        long y = Math.Max(0, top);
        for (int i = 0; i < rows.Count; i++)
        {
            tops[i] = (int)Math.Min(y, 1_000_000);
            if (!rows[i].Visible) continue;
            y += Math.Clamp(rows[i].Height, 0, 16384) + Math.Clamp(rows[i].Gap, 0, 256);
        }
        long total = y + Math.Clamp(bottomPad, 0, 256);
        return (tops, (int)Math.Clamp(total, 1, 1_000_000));
    }

    /// Wrap a row of buttons/chips/labels into lines, deterministically.
    ///
    /// This replaces WinForms FlowLayoutPanel everywhere (2026-12-14:
    /// hand-placed flow rows that were also Dock=Top + AutoSize had
    /// their manual bounds overridden by the parent's dock layout, so
    /// every composer row piled up at the top of the composer, hidden
    /// behind the drop panel, and the gaps allocated for them stayed
    /// blank).  One layout system means this arithmetic, not WinForms,
    /// decides where a row's children go.
    ///
    /// Greedy lines in order; an item wider than the row is clamped to
    /// the row (the caller caps long labels first and re-measures their
    /// wrapped height, so clamping here is only a safety net); hidden
    /// and zero-sized items take no room and get a zero place; items
    /// are centred vertically in their line; a right-aligned row shifts
    /// each whole line so its right edge is the row's right edge.
    /// Invariants the tests pin: every visible place is inside the
    /// width, no two visible places overlap, and Height is exactly the
    /// last line's bottom (0 when nothing is visible).
    public static ((int X, int Y, int W, int H)[] Places, int Height) WrapRows(
        IReadOnlyList<(int W, int H, bool Visible)> items, int width,
        int gap, int rowGap, bool alignRight = false)
    {
        int w = Math.Clamp(width, 1, 1_000_000);
        int g = Math.Clamp(gap, 0, 256), rg = Math.Clamp(rowGap, 0, 256);
        var places = new (int X, int Y, int W, int H)[items.Count];
        // Lines first, places second: vertical centring and right
        // alignment both need the finished line.
        var lines = new List<List<int>>();
        var line = new List<int>();
        long lineWidth = 0;
        for (int i = 0; i < items.Count; i++)
        {
            if (!items[i].Visible || items[i].W <= 0 || items[i].H <= 0) continue;
            int itemW = Math.Min(items[i].W, w);
            if (line.Count > 0 && lineWidth + g + itemW > w)
            {
                lines.Add(line);
                line = new List<int>();
                lineWidth = 0;
            }
            lineWidth += (line.Count > 0 ? g : 0) + itemW;
            line.Add(i);
        }
        if (line.Count > 0) lines.Add(line);

        long y = 0;
        foreach (var members in lines)
        {
            int lineH = 0, used = 0;
            foreach (int i in members)
            {
                lineH = Math.Max(lineH, Math.Clamp(items[i].H, 1, 16384));
                used += (used > 0 ? g : 0) + Math.Min(items[i].W, w);
            }
            int x = alignRight ? Math.Max(0, w - used) : 0;
            foreach (int i in members)
            {
                int itemW = Math.Min(items[i].W, w);
                int itemH = Math.Clamp(items[i].H, 1, 16384);
                places[i] = (x, (int)Math.Min(y + (lineH - itemH) / 2, 1_000_000), itemW, itemH);
                x += itemW + g;
            }
            y += lineH + rg;
        }
        return (places, lines.Count == 0 ? 0 : (int)Math.Clamp(y - rg, 1, 1_000_000));
    }

    /// Width of a row on one line (visible items plus gaps), 0 if empty.
    public static int NaturalWidth(
        IReadOnlyList<(int W, int H, bool Visible)> items, int gap)
    {
        long total = 0;
        int g = Math.Clamp(gap, 0, 256);
        foreach (var (w, h, visible) in items)
        {
            if (!visible || w <= 0 || h <= 0) continue;
            total += (total > 0 ? g : 0) + Math.Clamp(w, 1, 1_000_000);
        }
        return (int)Math.Clamp(total, 0, 1_000_000);
    }

    /// Where the header buttons go: right-aligned beside the title
    /// block when the whole row fits on one line, otherwise on their
    /// own full-width line below it (wrapping there if they must).
    /// Never over the title — the 2026-12-14 screenshot had Models and
    /// Honest limits sitting on top of the title because a docked flow
    /// row ignored its manual bounds.
    public static (bool Below, int X, int Width) HeaderButtons(
        int clientWidth, int margin, int gap, int titleBlockWidth, int buttonsNaturalWidth)
    {
        int m = Math.Clamp(margin, 0, 512);
        int content = Math.Max(1, clientWidth - 2 * m);
        int natural = Math.Clamp(buttonsNaturalWidth, 1, 1_000_000);
        if (natural <= content
            && (long)Math.Max(0, titleBlockWidth) + Math.Clamp(gap, 0, 512) + natural <= content)
            return (false, m + content - natural, natural);
        return (true, m, content);
    }

    /// One scroll position, clamped to the real range.  Content
    /// shorter than the viewport has exactly one position: 0.
    public static int ClampScroll(int y, int contentHeight, int viewportHeight) =>
        Math.Clamp(y, 0, Math.Max(0, contentHeight - Math.Max(0, viewportHeight)));

    /// Where a mouse wheel lands a scroll area.  `delta` is the raw
    /// WM_MOUSEWHEEL delta (120 per notch, positive = wheel up, and
    /// precision touchpads send fractions of a notch, which stay
    /// proportional instead of being rounded away to nothing).
    /// `lines` is the user's own Windows setting; -1 there means a
    /// page at a time.  The result is always inside the real range,
    /// so wheeling hard at either end stops at the end.
    public static int WheelScrollY(int current, int delta, int lines,
        int linePixels, int contentHeight, int viewportHeight)
    {
        if (delta == 0) return ClampScroll(current, contentHeight, viewportHeight);
        double perNotch = lines < 0
            ? Math.Max(1, viewportHeight * 0.9)
            : Math.Max(1, lines) * (double)Math.Clamp(linePixels, 1, 512);
        double move = -delta / 120.0 * perNotch;
        int pixels = (int)Math.Round(move);
        if (pixels == 0) pixels = Math.Sign(move);
        return ClampScroll(current + pixels, contentHeight, viewportHeight);
    }

    /// Two equal columns inside one width, gap between, nothing past
    /// either edge: the Options/Advanced field grid.  The right
    /// column's right edge is at most the width handed in, at any
    /// rounding, so a combo can never run out of its panel.
    public static ((int X, int W) Left, (int X, int W) Right) TwoColumns(int width, int gap)
    {
        int w = Math.Clamp(width, 1, 1_000_000);
        int g = Math.Clamp(gap, 0, Math.Max(0, w - 2));
        int half = Math.Max(1, (w - g) / 2);
        return ((0, half), (half + g, Math.Max(1, Math.Min(half, w - half - g))));
    }

    /// Where a popup (the tile menu) goes: right edge on its anchor's
    /// right, bottom on the anchor's bottom, flipped below the anchor
    /// when above would leave the working area, and clamped inside
    /// that area on both axes either way.  A popup bigger than the
    /// area is pinned to its top-left rather than centred off screen.
    public static (int X, int Y) PopupPlace(int anchorRight, int anchorBottom,
        int width, int height, int workLeft, int workTop, int workRight, int workBottom,
        int gap = 0)
    {
        int w = Math.Clamp(width, 1, 1_000_000), h = Math.Clamp(height, 1, 1_000_000);
        int x = Math.Clamp(anchorRight - w, workLeft, Math.Max(workLeft, workRight - w));
        int y = anchorBottom - h;
        if (y < workTop) y = anchorBottom + Math.Clamp(gap, 0, 256);
        y = Math.Clamp(y, workTop, Math.Max(workTop, workBottom - h));
        return (x, y);
    }

    /// A combo dropdown's width: its longest item when that fits
    /// between the closed box's left edge and the working area's
    /// right edge, otherwise exactly that room -- never the whole
    /// monitor's width from a box part-way across it, which ran the
    /// open list off screen.  The closed box itself is the floor
    /// only while it fits in that room.
    public static int DropDownWidth(int desired, int closedWidth,
        int boxLeft, int workLeft, int workRight)
    {
        int room = Math.Max(1, workRight - Math.Max(boxLeft, workLeft));
        int floor = Math.Min(Math.Clamp(closedWidth, 1, 1_000_000), room);
        return Math.Clamp(desired, floor, room);
    }
}
