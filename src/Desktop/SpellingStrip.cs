using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;
using Hamster.Spelling;

namespace KoeType.Desktop;

// Only open on demand. Show the last verified edit, without taking focus from the field.
internal sealed class SpellingStrip : Form
{
    private const TextFormatFlags Flags = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix |
        TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis;
    private readonly string original;
    private readonly ReviewWord[] slots;
    private readonly int[] picks;
    private readonly SpellingKeys keys;
    private readonly Rectangle? anchor;
    private readonly Rectangle area;
    private readonly float scale;
    private readonly Font normal, bold, candidate, counter, symbol;
    private readonly CandidateList list;
    private int active = -1;
    private int Index => picks[active];
    private Rectangle line, tray, underline;
    private string leftText = "", rightText = "", before = "", after = "";

    public SpellingStrip(string original, ReviewWord[] slots, int[] picks,
        SpellingKeys keys, TargetSnapshot target, Rectangle? anchor)
    {
        this.original = original;
        this.slots = slots;
        this.picks = picks;
        this.keys = keys;
        this.anchor = anchor;
        area = (anchor.HasValue ? Screen.FromRectangle(anchor.Value) : Screen.FromHandle(target.Foreground)).WorkingArea;
        scale = NativeMethods.GetScaleForPoint(area.Left + area.Width / 2, area.Top + area.Height / 2);
        normal = new Font("Yu Gothic UI", Px(16), GraphicsUnit.Pixel);
        bold = new Font("Yu Gothic UI", Px(17), FontStyle.Bold, GraphicsUnit.Pixel);
        candidate = new Font("Yu Gothic UI", Px(17), GraphicsUnit.Pixel);
        counter = new Font("Segoe UI", Px(12), GraphicsUnit.Pixel);
        symbol = new Font("Segoe UI Symbol", Px(19), GraphicsUnit.Pixel);
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        DoubleBuffered = true;
        BackColor = SystemColors.Window;
        list = new CandidateList(this)
        {
            BorderStyle = BorderStyle.None, IntegralHeight = false, TabStop = false, Cursor = Cursors.Hand,
            Font = candidate, DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = Px(34)
        };
        list.DrawItem += DrawCandidate;
        Controls.Add(list);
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
    private bool InReview(int i) => slots[i].Selectable;

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            normal.Dispose();
            bold.Dispose();
            candidate.Dispose();
            counter.Dispose();
            symbol.Dispose();
        }
        base.Dispose(disposing);
    }

    public void Display(int next)
    {
        list.Pressed = -1;
        var current = slots[next];
        bool sameWord = active == next;
        active = next;
        string preview = CorrectionDictionary.Compose(original, slots, picks);
        int start = current.Start;
        for (int i = 0; i < active; i++)
            start += slots[i].Candidates[picks[i]].Length - slots[i].Source.Length;
        leftText = preview[..start];
        rightText = preview[(start + Word(Index).Length)..];

        list.BeginUpdate();
        try
        {
            if (!sameWord)
            {
                list.Items.Clear();
                list.Items.AddRange(current.Candidates.ToArray());
                int width = Math.Clamp(current.Candidates.Max(w => WidthOf(w, candidate)) + Px(86), Px(168), Px(380));
                tray.Width = Math.Min(width, area.Width - Px(16));
            }
            int room = anchor is { } a ? Math.Max(a.Top - area.Top, area.Bottom - a.Bottom) : area.Height;
            int rows = Math.Clamp((room - Px(47) - 2 * Px(5)) / list.ItemHeight, 1, ConversionNavigation.CandidateRows);
            tray.Y = Px(41);
            tray.Height = list.ItemHeight * Math.Min(rows, list.Items.Count) + 2 * Px(5);
            Arrange();
            list.Bounds = Rectangle.Inflate(tray, -Px(5), -Px(5));
            list.SelectedIndex = Index;
            list.TopIndex = ConversionNavigation.FirstRow(Index, list.Items.Count, rows);
        }
        finally { list.EndUpdate(); }
        if (!Visible)
        {
            keys.Menu = Handle;
            Show();
        }
        Update();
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
        int offset = prefix - Px(15);
        offset = Math.Clamp(offset, width - limit, limit - tray.Width);
        line = new Rectangle(Math.Max(0, -offset), 0, width, Px(36));
        underline = new Rectangle(line.Left + prefix, 0, wordWidth, line.Height);
        tray.X = Math.Max(0, offset);
        int total = Math.Max(line.Right, tray.Right);
        Bounds = Place(area, anchor, new Size(total, tray.Bottom), line.Left, Px(6));
        using var top = Round(line, Px(9));
        using var bottom = Round(tray, Px(10));
        var shape = new Region(top);
        shape.Union(bottom);
        Region = shape;
        AccessibleName = before + Word(Index) + after;
        AccessibleDescription = Word(Index);
        list.AccessibleName = Word(Index);
        Invalidate();
    }

    internal static Rectangle Place(Rectangle area, Rectangle? anchor, Size size, int inset, int gap)
    {
        int x = anchor?.Left - inset ?? area.Left + (area.Width - size.Width) / 2;
        int y = anchor?.Bottom + gap ?? area.Bottom - size.Height - 2 * gap;
        if (y + size.Height > area.Bottom && anchor is { } a) y = a.Top - gap - size.Height;
        return new Rectangle(Math.Clamp(x, area.Left, Math.Max(area.Left, area.Right - size.Width)),
            Math.Clamp(y, area.Top, Math.Max(area.Top, area.Bottom - size.Height)), size.Width, size.Height);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x0021) { m.Result = 3; return; } // WM_MOUSEACTIVATE: MA_NOACTIVATE
        base.WndProc(ref m);
    }

    // Native list box accessibility and scrolling, with focus kept in the editor.
    private sealed class CandidateList(SpellingStrip owner) : ListBox
    {
        public int Pressed = -1;

        protected override void WndProc(ref Message m)
        {
            switch (m.Msg)
            {
                case 0x0021: m.Result = 3; return; // MA_NOACTIVATE
                case 0x0201: case 0x0203: // WM_LBUTTONDOWN / DBLCLK
                    Pressed = IndexFromPoint(new Point((int)m.LParam));
                    return;
                case 0x0202:
                    int hit = IndexFromPoint(new Point((int)m.LParam));
                    if (hit >= 0 && hit == Pressed && owner.keys.CheckTarget()) owner.keys.Click(owner.active, hit);
                    Pressed = -1;
                    return;
            }
            base.WndProc(ref m);
        }
    }

    private void DrawCandidate(object? sender, DrawItemEventArgs e)
    {
        var g = e.Graphics;
        g.FillRectangle(SystemBrushes.Window, e.Bounds);
        if (e.Index < 0 || e.Index >= list.Items.Count) return;
        bool selected = e.State.HasFlag(DrawItemState.Selected);
        Color ink = selected ? SystemColors.HighlightText : SystemColors.WindowText;
        var r = Rectangle.Inflate(e.Bounds, -Px(10), 0);
        if (selected)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var row = Round(e.Bounds, Px(7));
            using var brush = new SolidBrush(SystemInformation.HighContrast ? SystemColors.Highlight : Color.FromArgb(33, 51, 75));
            g.FillPath(brush, row);
            if (!SystemInformation.HighContrast) ink = Color.White;
            string position = $"{e.Index + 1} / {list.Items.Count}";
            TextRenderer.DrawText(g, position, counter, r, ink, Flags | TextFormatFlags.Right);
            r.Width -= Math.Max(Px(56), WidthOf(position, counter) + Px(8));
        }
        string word = (string)list.Items[e.Index]!;
        bool emoji = word is "❗" or "❕" or "‼️" or "⁉️";
        if (emoji && word != "❕" && !SystemInformation.HighContrast)
            ink = selected ? Color.FromArgb(255, 105, 100) : Color.FromArgb(213, 46, 46);
        TextRenderer.DrawText(g, emoji ? word[..1] : word, emoji ? symbol : candidate, r, ink, Flags);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (active < 0) return;
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var ink = SystemInformation.HighContrast ? SystemColors.WindowText : Color.FromArgb(25, 36, 56);
        var soft = SystemInformation.HighContrast ? ink : Color.FromArgb(82, 97, 118);
        using var border = new Pen(SystemInformation.HighContrast ? ink : Color.FromArgb(203, 210, 220), Px(1));
        using var outline = Round(new Rectangle(line.X, line.Y, line.Width - 1, line.Height - 1), Px(9));
        g.DrawPath(border, outline);
        using var frame = Round(new Rectangle(tray.X, tray.Y, tray.Width - 1, tray.Height - 1), Px(10));
        g.DrawPath(border, frame);
        void Draw(string text, Font font, Rectangle rect, Color color) =>
            TextRenderer.DrawText(g, text, font, rect, color, Flags | TextFormatFlags.HorizontalCenter);
        Draw(before, normal, new Rectangle(line.Left + Px(12), 0, WidthOf(before, normal), line.Height), soft);
        Draw(Word(Index), bold, underline, ink);
        Draw(after, normal, new Rectangle(underline.Right, 0, WidthOf(after, normal), line.Height), soft);
        using var accent = new Pen(SystemInformation.HighContrast ? ink : Color.FromArgb(216, 97, 38), Px(2));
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
    }
}
