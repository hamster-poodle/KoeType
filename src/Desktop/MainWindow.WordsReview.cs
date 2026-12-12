using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace KoeType.Desktop
{
    internal sealed partial class MainWindow
    {
        private const TextFormatFlags LineFlags = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix |
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter;

        private static void DrawFocus(Graphics g, Rectangle bounds, float radius, float scale)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using GraphicsPath path = Rounded(new RectangleF(bounds.X + scale, bounds.Y + scale, bounds.Width - 2 * scale - 1, bounds.Height - 2 * scale - 1), radius);
            using Pen pen = new Pen(Palette.Accent, Math.Max(2f, 2f * scale));
            g.DrawPath(pen, path);
        }

        /// <summary>
        /// A wrapping row of buttons whose height is the one it needs at its actual width. Measured unconstrained, a table
        /// would size it for its narrowest width, with every button on its own line, and leave that height empty below.
        /// </summary>
        private sealed class WrapFlow : FlowLayoutPanel
        {
            public WrapFlow()
            {
                WrapContents = true;
                Margin = new Padding(0);
            }

            public override Size GetPreferredSize(Size proposedSize)
            {
                Size natural = base.GetPreferredSize(proposedSize);
                if (Width <= 0) return natural;
                return new Size(natural.Width, base.GetPreferredSize(new Size(Width, 0)).Height);
            }
        }

        /// <summary>A quiet text button ("+ New group", "Cancel"); red for removing.</summary>
        private sealed class LinkButton : Button
        {
            private readonly bool danger;
            private bool hover, pressed;

            public LinkButton(bool danger)
            {
                this.danger = danger;
                SetStyle(ControlStyles.OptimizedDoubleBuffer, true);
                AutoSize = true;
                AutoSizeMode = AutoSizeMode.GrowAndShrink;
                MinimumSize = new Size(0, 32);
                Padding = new Padding(8, 0, 8, 0);
                FlatStyle = FlatStyle.Flat;
                FlatAppearance.BorderSize = 0;
                UseMnemonic = false;
                UseVisualStyleBackColor = false;
                Cursor = Cursors.Hand;
            }

            protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
            protected override void OnMouseLeave(EventArgs e) { hover = pressed = false; Invalidate(); base.OnMouseLeave(e); }
            protected override void OnMouseDown(MouseEventArgs e) { pressed = e.Button == MouseButtons.Left; Invalidate(); base.OnMouseDown(e); }
            protected override void OnMouseUp(MouseEventArgs e) { pressed = false; Invalidate(); base.OnMouseUp(e); }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.Clear(Parent?.BackColor ?? Palette.Sheet);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                float scale = DeviceDpi / 96f;
                if (Enabled && (hover || pressed))
                {
                    using GraphicsPath path = Rounded(new RectangleF(0, 0, Width - 1, Height - 1), 8 * scale);
                    using SolidBrush wash = new SolidBrush(danger ? Palette.AccentWash : pressed ? Palette.Rule : Palette.PaperDeep);
                    g.FillPath(wash, path);
                }
                Color ink = !Enabled ? Palette.InkFaint : danger ? Palette.Accent : hover ? Palette.Ink : Palette.InkSoft;
                TextRenderer.DrawText(g, Text, Font, ClientRectangle, ink, LineFlags);
                if (Focused && ShowFocusCues) DrawFocus(g, ClientRectangle, 8 * scale, scale);
            }
        }

        /// <summary>The selected words of a correction, as a quiet tag.</summary>
        private sealed class PillLabel : Label
        {
            public PillLabel()
            {
                SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
                AutoSize = true;
                UseMnemonic = false;
                Padding = new Padding(10, 3, 10, 3);
                ForeColor = Palette.InkSoft;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.Clear(Parent?.BackColor ?? Palette.Sheet);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using GraphicsPath path = Rounded(new RectangleF(0, 0, Width - 1, Height - 1), Height / 2f);
                using SolidBrush fill = new SolidBrush(Palette.PaperDeep);
                g.FillPath(fill, path);
                TextRenderer.DrawText(g, Text, Font, ClientRectangle, ForeColor, LineFlags);
            }
        }

        /// <summary>One group of equal spellings as tags, with a pencil; click, Enter or Space opens its editor.</summary>
        private sealed class GroupRow : Control
        {
            private readonly IReadOnlyList<string> terms;
            private readonly Timer flash = new Timer { Interval = 40 };
            private float flashLevel;
            private bool hover;

            public GroupRow(IReadOnlyList<string> terms)
            {
                this.terms = terms;
                SetStyle(ControlStyles.Selectable | ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                    ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.StandardClick, true);
                TabStop = true;
                Cursor = Cursors.Hand;
                AccessibleRole = AccessibleRole.PushButton;
                Anchor = AnchorStyles.Left | AnchorStyles.Right;
                Margin = new Padding(0);
                flash.Tick += (_, _) =>
                {
                    flashLevel = Math.Max(0f, flashLevel - 0.03f);
                    if (flashLevel == 0f) flash.Stop();
                    Invalidate();
                };
            }

            [System.ComponentModel.DefaultValue(false)]
            public bool RuleTop { get; set; }

            public IReadOnlyList<string> Terms => terms;

            public void Flash()
            {
                flashLevel = 1f;
                flash.Start();
            }

            private int L(int logical) => LogicalToDeviceUnits(logical);

            private int ChipHeight => Font.Height + L(6);

            /// <summary>Tag rectangles from the left, wrapping before the pencil; and the height they need.</summary>
            private (List<Rectangle> Chips, int Height) Arrange(int width)
            {
                int pad = L(6), gap = L(6), right = width - pad - L(18) - L(10);
                var chips = new List<Rectangle>();
                int x = pad, y = pad + L(2);
                foreach (string term in terms)
                {
                    int w = Math.Min(right - pad, TextRenderer.MeasureText(term, Font, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Width + L(20));
                    if (x > pad && x + w > right)
                    {
                        x = pad;
                        y += ChipHeight + gap;
                    }
                    chips.Add(new Rectangle(x, y, Math.Max(L(24), w), ChipHeight));
                    x += w + gap;
                }
                return (chips, Math.Max(L(44), y + ChipHeight + pad + L(2)));
            }

            protected override void OnSizeChanged(EventArgs e)
            {
                base.OnSizeChanged(e);
                int height = Arrange(Width).Height;
                if (Height != height) Height = height;
            }

            protected override void OnFontChanged(EventArgs e)
            {
                base.OnFontChanged(e);
                Height = Arrange(Width).Height;
            }

            protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
            protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
            protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
            protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
            protected override void OnMouseDown(MouseEventArgs e) { Focus(); base.OnMouseDown(e); }

            protected override bool IsInputKey(Keys keyData) => keyData is Keys.Enter or Keys.Space || base.IsInputKey(keyData);

            protected override void OnKeyDown(KeyEventArgs e)
            {
                base.OnKeyDown(e);
                if (e.KeyCode is Keys.Enter or Keys.Space && !e.Control && !e.Alt)
                {
                    e.Handled = e.SuppressKeyPress = true;
                    OnClick(EventArgs.Empty);
                }
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.Clear(Parent?.BackColor ?? Palette.Sheet);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                float scale = DeviceDpi / 96f;
                if (RuleTop)
                {
                    using Pen rule = new Pen(Palette.Rule);
                    g.DrawLine(rule, 0, 0, Width, 0);
                }
                var inner = new RectangleF(0, L(2), Width - 1, Height - 1 - L(4));
                if (hover || flashLevel > 0)
                {
                    Color wash = flashLevel > 0 ? Blend(Palette.WarmWash, hover ? Palette.Paper : Palette.Sheet, flashLevel) : Palette.Paper;
                    using GraphicsPath back = Rounded(inner, 10 * scale);
                    using SolidBrush brush = new SolidBrush(wash);
                    g.FillPath(brush, back);
                }

                var (chips, _) = Arrange(Width);
                using (SolidBrush fill = new SolidBrush(Palette.SheetBright))
                using (Pen border = new Pen(Palette.Rule, Math.Max(1f, scale)))
                {
                    for (int i = 0; i < chips.Count; i++)
                    {
                        Rectangle chip = chips[i];
                        using GraphicsPath path = Rounded(new RectangleF(chip.X + 0.5f, chip.Y + 0.5f, chip.Width - 1, chip.Height - 1), chip.Height / 2f);
                        g.FillPath(fill, path);
                        g.DrawPath(border, path);
                        TextRenderer.DrawText(g, terms[i], Font, Rectangle.Inflate(chip, -L(8), 0), Palette.Ink,
                            LineFlags | TextFormatFlags.EndEllipsis);
                    }
                }

                // Pencil, centred on the first line of tags.
                float size = 18 * scale;
                float px = Width - L(6) - size - L(4), py = (chips.Count > 0 ? chips[0].Y + chips[0].Height / 2f : Height / 2f) - size / 2;
                using (Pen pen = new Pen(hover || Focused ? Palette.Ink : Palette.InkFaint, 1.4f * scale) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round })
                {
                    float u = size / 24f;
                    PointF P(float x, float y) => new PointF(px + x * u, py + y * u);
                    g.DrawPolygon(pen, new[] { P(4, 20), P(8, 20), P(18.5f, 9.5f), P(14.5f, 5.5f), P(4, 16) });
                    g.DrawLine(pen, P(13.5f, 6.5f), P(17.5f, 10.5f));
                }

                if (Focused && ShowFocusCues) DrawFocus(g, Rectangle.Round(inner), 10 * scale, scale);
            }

            private static Color Blend(Color a, Color b, float amount) => Color.FromArgb(
                (int)(b.R + (a.R - b.R) * amount), (int)(b.G + (a.G - b.G) * amount), (int)(b.B + (a.B - b.B) * amount));

            protected override void Dispose(bool disposing)
            {
                if (disposing) flash.Dispose();
                base.Dispose(disposing);
            }
        }

        /// <summary>One field of the editor, with × when the group has more than two spellings.</summary>
        private sealed class TermField : Panel
        {
            public TermField(MainWindow window, string value, int number, bool removable)
            {
                SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
                BackColor = Color.White;
                Box = new TextBox
                {
                    Name = "groupTerm", BorderStyle = BorderStyle.None, Font = window.transcriptFont, Text = value, BackColor = Color.White,
                    ForeColor = Palette.Ink,
                    AccessibleName = CorrectionText("term", "表記 {n}", "Spelling {n}").Replace("{n}", number.ToString(), StringComparison.Ordinal),
                };
                Controls.Add(Box);
                if (removable)
                {
                    Remove = new LinkButton(false)
                    {
                        Name = "removeTerm", Text = "×", Font = window.bodyFont, AutoSize = false, MinimumSize = Size.Empty, Padding = Padding.Empty,
                        AccessibleName = CorrectionText("removeTerm", "表記 {n}を削除", "Remove spelling {n}").Replace("{n}", number.ToString(), StringComparison.Ordinal),
                    };
                    Controls.Add(Remove);
                }
                Box.Enter += (_, _) => Invalidate();
                Box.Leave += (_, _) => Invalidate();
                Click += (_, _) => Box.Focus();
            }

            public TextBox Box { get; }

            public LinkButton? Remove { get; }

            protected override void OnLayout(LayoutEventArgs levent)
            {
                base.OnLayout(levent);
                int pad = LogicalToDeviceUnits(10), button = Height - LogicalToDeviceUnits(6);
                int right = Remove != null ? button + LogicalToDeviceUnits(4) : pad;
                Box.SetBounds(pad, (Height - Box.Height) / 2, Math.Max(1, Width - pad - right), Box.Height);
                Remove?.SetBounds(Width - button - LogicalToDeviceUnits(3), (Height - button) / 2, button, button);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.Clear(Parent?.BackColor ?? Palette.SheetBright);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                float scale = DeviceDpi / 96f;
                bool focused = Box.Focused;
                using GraphicsPath path = Rounded(new RectangleF(scale, scale, Width - 2 * scale - 1, Height - 2 * scale - 1), 8 * scale);
                using (SolidBrush fill = new SolidBrush(Color.White)) g.FillPath(fill, path);
                using (Pen pen = new Pen(focused ? Palette.Accent : Palette.RuleStrong, focused ? Math.Max(2f, 2f * scale) : Math.Max(1f, scale)))
                    g.DrawPath(pen, path);
            }
        }

        /// <summary>
        /// The inline editor of one group: a field per spelling, "+ Add spelling", and Remove / Cancel / Save. Enter saves,
        /// Esc cancels. The fields' values live in the window's list, so a rebuild (a new field, the language) keeps them.
        /// </summary>
        private sealed class GroupEditor : Panel
        {
            private readonly List<string> values;
            private readonly List<TermField> fields = new List<TermField>();
            private readonly LinkButton add, remove, cancel;
            private readonly Button save;

            public GroupEditor(MainWindow window, List<string> values, bool existing)
            {
                this.values = values;
                SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
                BackColor = Palette.SheetBright;
                Anchor = AnchorStyles.Left | AnchorStyles.Right;
                Margin = new Padding(0, 4, 0, 6);
                int tab = 0;
                for (int i = 0; i < values.Count; i++)
                {
                    int n = i;
                    var field = new TermField(window, values[i], i + 1, values.Count > 2) { TabIndex = tab++ };
                    field.Box.TextChanged += (_, _) =>
                    {
                        this.values[n] = field.Box.Text;
                        Changed?.Invoke();
                    };
                    field.Box.KeyDown += OnFieldKey;
                    if (field.Remove != null) field.Remove.Click += (_, _) => FieldRemoved?.Invoke(n);
                    fields.Add(field);
                    Controls.Add(field);
                }
                add = new LinkButton(false) { Name = "addTerm", Font = window.bodyFont, TabIndex = tab++, Text = Plus(CorrectionText("addTerm", "表記を追加", "Add spelling")) };
                remove = new LinkButton(true) { Name = "removeGroup", Font = window.bodyFont, TabIndex = tab++, Visible = existing, Text = CorrectionText("remove", "削除", "Remove") };
                cancel = new LinkButton(false) { Name = "cancelGroup", Font = window.bodyFont, TabIndex = tab++, Text = CorrectionText("cancel", "キャンセル", "Cancel") };
                save = MakeButton("saveGroup", true);
                save.TabIndex = tab;
                save.Text = CorrectionText("save", "保存", "Save");
                add.Click += (_, _) => AddRequested?.Invoke();
                remove.Click += (_, _) => RemoveRequested?.Invoke();
                cancel.Click += (_, _) => CancelRequested?.Invoke();
                save.Click += (_, _) => SaveRequested?.Invoke();
                Controls.AddRange(new Control[] { add, remove, cancel, save });
                KeyDown += OnFieldKey;
            }

            public event Action? Changed, SaveRequested, CancelRequested, RemoveRequested, AddRequested;

            public event Action<int>? FieldRemoved;

            [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
            public bool SaveEnabled { get => save.Enabled; set => save.Enabled = value; }

            public int FocusedField => fields.FindIndex(f => f.ContainsFocus);

            public void FocusField(int index)
            {
                if (index < 0 || index >= fields.Count) return;
                fields[index].Box.Focus();
                fields[index].Box.SelectAll();
            }

            private void OnFieldKey(object? sender, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter)
                {
                    e.Handled = e.SuppressKeyPress = true;
                    if (save.Enabled) SaveRequested?.Invoke();
                }
            }

            private int L(int logical) => LogicalToDeviceUnits(logical);

            /// <summary>Fields share each line (at least 150 wide each), then the actions: Add on the left, the rest on the right.</summary>
            protected override void OnLayout(LayoutEventArgs levent)
            {
                base.OnLayout(levent);
                if (save == null) return; // still being built
                int pad = L(12), gap = L(8), inner = Math.Max(1, Width - pad * 2);
                int fieldHeight = Math.Max(L(36), fields.Count > 0 ? fields[0].Box.PreferredHeight + L(14) : 0);
                int perLine = Math.Max(1, Math.Min(fields.Count, (inner + gap) / (L(150) + gap)));
                int y = pad;
                for (int i = 0; i < fields.Count; i++)
                {
                    int line = i / perLine, column = i % perLine;
                    int inLine = Math.Min(perLine, fields.Count - line * perLine);
                    int width = (inner - gap * (inLine - 1)) / inLine;
                    fields[i].SetBounds(pad + column * (width + gap), pad + line * (fieldHeight + gap), width, fieldHeight);
                    y = pad + (line + 1) * (fieldHeight + gap) - gap;
                }
                y += L(10);

                Size Pref(Control c) => c.GetPreferredSize(Size.Empty);
                var right = new List<Control>();
                if (remove.Visible) right.Add(remove);
                right.Add(cancel);
                right.Add(save);
                int rightWidth = 0, barHeight = Pref(add).Height;
                foreach (Control c in right)
                {
                    rightWidth += Pref(c).Width + (rightWidth > 0 ? gap : 0);
                    barHeight = Math.Max(barHeight, Pref(c).Height);
                }
                Size addSize = Pref(add);
                if (addSize.Width + gap * 2 + rightWidth <= inner)
                {
                    add.SetBounds(pad, y + (barHeight - addSize.Height) / 2, addSize.Width, addSize.Height);
                }
                else
                {
                    add.SetBounds(pad, y, addSize.Width, addSize.Height);
                    y += addSize.Height + gap;
                }
                int x = Math.Max(pad, Width - pad - rightWidth);
                foreach (Control c in right)
                {
                    Size size = Pref(c);
                    c.SetBounds(x, y + (barHeight - size.Height) / 2, size.Width, size.Height);
                    x += size.Width + gap;
                }
                int height = y + barHeight + pad;
                if (Height != height) Height = height;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.Clear(Parent?.BackColor ?? Palette.Sheet);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                float scale = DeviceDpi / 96f;
                using GraphicsPath path = Rounded(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), 12 * scale);
                using (SolidBrush fill = new SolidBrush(Palette.SheetBright)) g.FillPath(fill, path);
                using (Pen pen = new Pen(Palette.RuleStrong, Math.Max(1f, scale))) g.DrawPath(pen, path);
            }
        }
    }
}
