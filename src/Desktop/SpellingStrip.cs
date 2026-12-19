using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Hamster.Spelling;

namespace KoeType.Desktop;

// Both the temporary line and the strip are drawn above the other app. Its actual selection
// is untouched until all decisions have been made and TextInsertion verifies the target again.
internal sealed class SpellingStrip : Form
{
    private const TextFormatFlags Flags = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix |
        TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis;
    private readonly string original;
    private readonly ReviewWord[] slots;
    private readonly HashSet<int> loaded = [];
    private readonly int[] picks;
    private readonly WindowsCandidates candidates;
    private readonly SpellingKeys keys;
    private readonly Rectangle? anchor;
    private readonly Rectangle area;
    private readonly float scale;
    private readonly Font normal, bold;
    private int active = -1, first, count, cell, edge, pressed = -1;
    private int Index => picks[active];
    private Rectangle line, tray, underline;
    private string leftText = "", rightText = "", before = "", after = "";
    private bool moving;

    public SpellingStrip(string original, ReviewWord[] slots, int[] picks, WindowsCandidates candidates,
        SpellingKeys keys, TargetSnapshot target, Rectangle? anchor)
    {
        this.original = original;
        this.slots = slots;
        this.picks = picks;
        this.candidates = candidates;
        this.keys = keys;
        this.anchor = anchor;
        area = (anchor.HasValue ? Screen.FromRectangle(anchor.Value) : Screen.FromHandle(target.Foreground)).WorkingArea;
        scale = NativeMethods.GetScaleForPoint(area.Left + area.Width / 2, area.Top + area.Height / 2);
        var family = SystemFonts.MessageBoxFont?.FontFamily ?? FontFamily.GenericSansSerif;
        normal = new Font(family, Px(16), GraphicsUnit.Pixel);
        bold = new Font(family, Px(17), FontStyle.Bold, GraphicsUnit.Pixel);
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        DoubleBuffered = true;
        BackColor = Color.FromArgb(255, 254, 251);
        AccessibleRole = AccessibleRole.List;
    }

    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= NativeMethods.WS_EX_NOACTIVATE | NativeMethods.WS_EX_TOPMOST | NativeMethods.WS_EX_TOOLWINDOW;
            return cp;
        }
    }

    // Keep every resolved spelling in the sentence and its offset calculations.
    // Only the words in scope get underlines, candidate lookups and navigation.
    private bool InReview(int i) => keys.FullReviewRequested ? slots[i].Selectable : slots[i].Prompt;

    public async Task<InsertOutcome?> PromptAsync(CancellationToken cancellation)
    {
        int[] selectable;
        bool full;
        do
        {
            full = keys.FullReviewRequested;
            selectable = Enumerable.Range(0, slots.Length).Where(InReview).ToArray();
            if (selectable.Length == 0)
            {
                if (!full) return null;
                selectable = [0]; // Explicit review of a literal-only result still waits for Enter.
            }
            await SelectWordAsync(selectable[0], cancellation);
            // Space can still expand the scope during the first lookup.
        } while (full != keys.FullReviewRequested);
        if (!keys.CheckTarget()) return keys.Failure;
        Show();
        Update();
        keys.Showing = true;
        int position = 0;
        while (keys.CheckTarget())
        {
            var key = await keys.NextAsync(cancellation);
            cancellation.ThrowIfCancellationRequested();
            if (key == Keys.Enter)
            {
                moving = true;
                // Keep the registration until the physical key is released:
                // auto-repeat in the target app could otherwise send a message.
                while (NativeMethods.IsKeyDown((int)Keys.Enter)) await Task.Delay(15, cancellation);
                return keys.CheckTarget() ? null : keys.Failure;
            }
            int delta = key is Keys.Left or Keys.Up ? -1 : 1;
            if (selectable.Length > 1 && key is Keys.Left or Keys.Right)
            {
                position = (position + delta + selectable.Length) % selectable.Length;
                await SelectWordAsync(selectable[position], cancellation);
            }
            else MoveBy(delta);
        }
        return keys.Failure;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            normal.Dispose();
            bold.Dispose();
        }
        base.Dispose(disposing);
    }

    private async Task SelectWordAsync(int next, CancellationToken cancellation)
    {
        moving = true;
        pressed = -1;
        var current = slots[next];
        if (current.Reading.Length > 0 && loaded.Add(next))
        {
            string selected = current.Candidates[picks[next]];
            var menu = await candidates.ManualAsync(current.Reading, selected, current.Candidates).WaitAsync(cancellation);
            current = slots[next] = current with { Candidates = menu };
            picks[next] = Array.IndexOf(menu, selected);
        }
        cancellation.ThrowIfCancellationRequested();
        active = next;
        string preview = CorrectionDictionary.Compose(original, slots, picks);
        int start = current.Start;
        for (int i = 0; i < active; i++)
            start += slots[i].Candidates[picks[i]].Length - slots[i].Source.Length;
        leftText = preview[..start];
        rightText = preview[(start + Word(Index).Length)..];

        int limit = Math.Min(area.Width - Px(16), Px(640));
        // Even a long alias must leave room for both kana and the initial spelling.
        int minimumCells = current.Reading.Length > 0 ? Math.Min(3, current.Candidates.Count) : 1;
        cell = Math.Min((limit - 2 * Px(30) - Px(10)) / minimumCells,
            Math.Max(Px(74), current.Candidates.Max(w => WidthOf(w, bold)) + Px(34)));
        edge = cell * current.Candidates.Count + Px(10) > limit ? Px(30) : 0;
        count = Math.Min(current.Candidates.Count, Math.Max(1, (limit - 2 * edge - Px(10)) / cell));
        first = Math.Max(0, Index - count + 1);
        tray = new Rectangle(0, Px(41), count * cell + 2 * edge + Px(10), Px(48));
        Arrange();
        moving = false;
    }

    private int Px(int value) => (int)Math.Round(value * scale);
    private string Word(int i) => slots[active].Candidates[i];
    // GDI measures the ellipsis itself when DT_END_ELLIPSIS is set on an empty layout rect.
    private static int WidthOf(string text, Font font) =>
        TextRenderer.MeasureText(text, font, Size.Empty, Flags & ~TextFormatFlags.EndEllipsis).Width;

    private string Fit(string text, int width, bool tail)
    {
        if (WidthOf(text, normal) <= width) return text;
        var starts = StringInfo.ParseCombiningCharacters(text);
        for (int n = Math.Min(40, starts.Length - 1); n > 0; n--)
        {
            string part = tail ? "…" + text[starts[^n]..] : text[..starts[n]] + "…";
            if (WidthOf(part, normal) <= width) return part;
        }
        return "";
    }

    private static GraphicsPath Round(Rectangle bounds, int radius)
    {
        var path = new GraphicsPath();
        path.AddRoundedRectangle(bounds, new Size(radius, radius));
        return path;
    }

    private void Arrange()
    {
        int limit = Math.Min(area.Width - Px(16), Px(640));
        int wordWidth = Math.Min(WidthOf(Word(Index), bold), limit - Px(24));
        int free = limit - wordWidth - Px(24);
        before = Fit(leftText, Math.Max(free / 2, free - WidthOf(rightText, normal)), true);
        after = Fit(rightText, free - WidthOf(before, normal), false);
        int prefix = Px(12) + WidthOf(before, normal);
        int width = prefix + wordWidth + WidthOf(after, normal) + Px(12);
        int offset = prefix + wordWidth / 2 - (Px(5) + edge + cell / 2);
        offset = Math.Clamp(offset, width - limit, limit - tray.Width);
        line = new Rectangle(Math.Max(0, -offset), 0, width, Px(36));
        underline = new Rectangle(line.Left + prefix, 0, wordWidth, line.Height);
        tray.X = Math.Max(0, offset);
        int total = Math.Max(line.Right, tray.Right);
        int x = anchor?.Left - line.Left ?? area.Left + (area.Width - total) / 2;
        int y = anchor?.Bottom + Px(6) ?? area.Bottom - tray.Bottom - Px(12);
        if (y + tray.Bottom > area.Bottom && anchor is { } a) y = a.Top - Px(6) - tray.Bottom;
        Bounds = new Rectangle(Math.Clamp(x, area.Left, area.Right - total),
            Math.Clamp(y, area.Top, area.Bottom - tray.Bottom), total, tray.Bottom);
        using var top = Round(line, Px(9));
        using var bottom = Round(tray, Px(14));
        var shape = new Region(top);
        shape.Union(bottom);
        Region = shape;
        AccessibleName = before + Word(Index) + after;
        AccessibleDescription = Word(Index);
        Invalidate();
    }

    private void MoveBy(int delta)
    {
        int length = slots[active].Candidates.Count;
        picks[active] = (Index + length + delta) % length;
        first = Math.Clamp(first, Index - count + 1, Index);
        Arrange();
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x0021) { m.Result = 3; return; } // WM_MOUSEACTIVATE: MA_NOACTIVATE
        base.WndProc(ref m);
    }

    internal Rectangle Cell(int i) => new(tray.Left + Px(5) + edge + i * cell, tray.Top + Px(5), cell, tray.Height - 2 * Px(5));
    private int Hit(Point p)
    {
        if (!tray.Contains(p)) return -1;
        if (edge > 0 && p.X < Cell(0).Left) return -2;
        if (edge > 0 && p.X >= Cell(count - 1).Right) return -3;
        for (int i = 0; i < count; i++) if (Cell(i).Contains(p)) return first + i;
        return -1;
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (!moving && e.Button == MouseButtons.Left) pressed = Hit(e.Location);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left || moving || !keys.CheckTarget()) return;
        int hit = Hit(e.Location);
        if (hit != pressed) return;
        pressed = -1;
        if (hit >= 0)
        {
            MoveBy(hit - Index);
            keys.Send(Keys.Enter);
        }
        else if (hit < -1) MoveBy(hit == -2 ? -1 : 1);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (active < 0) return;
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var ink = Color.FromArgb(35, 31, 27);
        var soft = Color.FromArgb(101, 94, 86);
        using var border = new Pen(Color.FromArgb(203, 196, 185), Px(1));
        using var outline = Round(new Rectangle(line.X, line.Y, line.Width - 1, line.Height - 1), Px(9));
        g.DrawPath(border, outline);
        void Draw(string text, Font font, Rectangle rect, Color color) =>
            TextRenderer.DrawText(g, text, font, rect, color, Flags | TextFormatFlags.HorizontalCenter);
        Draw(before, normal, new Rectangle(line.Left + Px(12), 0, WidthOf(before, normal), line.Height), soft);
        Draw(Word(Index), bold, underline, ink);
        Draw(after, normal, new Rectangle(underline.Right, 0, WidthOf(after, normal), line.Height), soft);
        using var accent = new Pen(Color.FromArgb(195, 66, 45), Px(2));
        g.DrawLine(accent, underline.Left, Px(31), underline.Right, Px(31));
        using var pending = new Pen(soft, Px(1)) { DashStyle = DashStyle.Dot };
        int start = slots[active].Start + slots[active].Source.Length;
        int length = 0;
        for (int i = active + 1; i < slots.Length; i++)
        {
            length += slots[i].Start - start;
            int end = length + slots[i].Candidates[picks[i]].Length;
            if (end > after.Length || (after.Length < rightText.Length && end == after.Length)) break;
            if (InReview(i))
                g.DrawLine(pending, underline.Right + WidthOf(after[..length], normal), Px(31),
                    underline.Right + WidthOf(after[..end], normal), Px(31));
            start = slots[i].Start + slots[i].Source.Length;
            length = end;
        }
        start = slots[active].Start;
        length = before.Length;
        for (int i = active - 1; i >= 0; i--)
        {
            length -= start - slots[i].Start - slots[i].Source.Length;
            int begin = length - slots[i].Candidates[picks[i]].Length;
            if (begin < 0 || (before.Length < leftText.Length && begin == 0)) break;
            if (InReview(i))
                g.DrawLine(pending, underline.Left - WidthOf(before[begin..], normal), Px(31),
                    underline.Left - WidthOf(before[length..], normal), Px(31));
            start = slots[i].Start;
            length = begin;
        }
        using var dark = new SolidBrush(Color.FromArgb(40, 41, 44));
        using var light = new SolidBrush(Color.FromArgb(255, 250, 240));
        using var background = Round(tray, Px(14));
        g.FillPath(dark, background);
        if (edge > 0)
        {
            Draw("‹", bold, new Rectangle(tray.Left, tray.Top, edge, tray.Height), Color.White);
            Draw("›", bold, new Rectangle(tray.Right - edge, tray.Top, edge, tray.Height), Color.White);
        }
        for (int i = 0; i < count; i++)
        {
            var r = Cell(i);
            bool selected = first + i == Index;
            if (selected)
            {
                using var pill = Round(r, Px(10));
                g.FillPath(light, pill);
                r.Width -= Px(17);
                int x = r.Left + (r.Width + Math.Min(r.Width, WidthOf(Word(Index), bold))) / 2 + Px(5);
                int y = r.Top + r.Height / 2 + Px(2);
                using var pen = new Pen(soft, 1.5f * scale);
                g.DrawLines(pen, [new Point(x + Px(11), y - Px(7)), new Point(x + Px(11), y), new Point(x, y)]);
                g.DrawLines(pen, [new Point(x + Px(4), y - Px(4)), new Point(x, y), new Point(x + Px(4), y + Px(4))]);
            }
            Draw(Word(first + i), selected ? bold : normal, r, selected ? ink : Color.White);
        }
    }
}
