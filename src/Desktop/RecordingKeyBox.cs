using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace KoeType.Desktop
{
    /// <summary>One entry of the recording-key list: a shortcut, or the "press a key to set" action.</summary>
    internal sealed class RecordingKeyItem
    {
        private RecordingKeyItem(HotkeyGesture? gesture, string label)
        {
            Gesture = gesture;
            Label = label;
        }

        public static RecordingKeyItem ForGesture(HotkeyGesture gesture, string label) => new RecordingKeyItem(gesture, label);

        public static RecordingKeyItem Capture(string label) => new RecordingKeyItem(null, label);

        /// <summary>Null for the capture action.</summary>
        public HotkeyGesture? Gesture { get; }

        public bool IsCapture => !Gesture.HasValue;

        public string Label { get; set; }

        /// <summary>Shown above this entry in the open list, like an option group's label.</summary>
        public string? GroupCaption { get; set; }

        public override string ToString() => Label;
    }

    internal enum KeyCaptureMode
    {
        Idle,

        /// <summary>Waiting for a key; every key press is reported instead of acting on the list.</summary>
        Listening,

        /// <summary>A key was accepted and is still held; its repeats and release are swallowed.</summary>
        Settling,
    }

    internal enum KeyCaptureProblem
    {
        Esc,
        ImeKey,
    }

    /// <summary>
    /// The recording-key dropdown. While capturing, the next physical key (with the modifiers held) is reported instead
    /// of moving the selection; auto-repeat and every key-up are swallowed, so nothing reaches the list, the dialog keys
    /// or menu mode. Plain list keys (arrows, Page Up/Down, Home, End) leave capture and then move through the list.
    /// </summary>
    internal sealed class RecordingKeyBox : ComboBox
    {
        private const int WM_KEYDOWN = 0x0100;
        private const int WM_KEYUP = 0x0101;
        private const int WM_CHAR = 0x0102;
        private const int WM_SYSKEYDOWN = 0x0104;
        private const int WM_SYSKEYUP = 0x0105;
        private const int WM_SYSCHAR = 0x0106;
        private const int WM_MOUSEWHEEL = 0x020A;
        private const int WM_PAINT = 0x000F;
        private const int WM_PRINT = 0x0317;
        private const int WM_PRINTCLIENT = 0x0318;
        private const long PreviousKeyState = 0x40000000;

        private KeyCaptureMode mode;

        public RecordingKeyBox()
        {
            DropDownStyle = ComboBoxStyle.DropDownList;
            DrawMode = DrawMode.OwnerDrawVariable;
            FlatStyle = FlatStyle.Flat;
            IntegralHeight = false;
            MaxDropDownItems = 14;
            SetStyle(ControlStyles.OptimizedDoubleBuffer, true);
        }

        public event EventHandler<HotkeyGesture>? GestureEntered;

        public event EventHandler<HotkeyModifiers>? ModifiersHeld;

        public event EventHandler<KeyCaptureProblem>? ProblemKey;

        public event EventHandler<Keys>? KeyReleased;

        public event EventHandler? CaptureCancelled;

        /// <summary>Plain Tab / Shift+Tab: leave capture and move focus (true = forward).</summary>
        public event EventHandler<bool>? TabOut;

        /// <summary>A plain list key: leave capture; the key then moves the selection as usual.</summary>
        public event EventHandler? ListKeyOut;

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public KeyCaptureMode CaptureMode
        {
            get => mode;
            set
            {
                if (mode == value)
                {
                    return;
                }

                mode = value;
                Invalidate();
            }
        }

        [System.ComponentModel.DefaultValue(typeof(Color), "White")]
        public Color SurfaceColor { get; set; } = Color.White;

        [System.ComponentModel.DefaultValue(typeof(Color), "Black")]
        public Color InkColor { get; set; } = Color.Black;

        [System.ComponentModel.DefaultValue(typeof(Color), "Gray")]
        public Color MutedColor { get; set; } = Color.Gray;

        [System.ComponentModel.DefaultValue(typeof(Color), "Silver")]
        public Color RuleColor { get; set; } = Color.Silver;

        [System.ComponentModel.DefaultValue(typeof(Color), "DarkGray")]
        public Color FrameColor { get; set; } = Color.DarkGray;

        [System.ComponentModel.DefaultValue(typeof(Color), "Firebrick")]
        public Color AccentColor { get; set; } = Color.Firebrick;

        [System.ComponentModel.DefaultValue(typeof(Color), "MistyRose")]
        public Color AccentWashColor { get; set; } = Color.MistyRose;

        [System.ComponentModel.DefaultValue(null)]
        public Font? CaptionFont { get; set; }

        /// <summary>Lets screen readers hear an updated label of the selected entry.</summary>
        public void NotifyValueChanged()
        {
            if (IsHandleCreated)
            {
                AccessibilityNotifyClients(AccessibleEvents.NameChange, -1);
                AccessibilityNotifyClients(AccessibleEvents.ValueChange, -1);
            }
        }

        public void UpdateItemHeight()
        {
            if (!IsHandleCreated)
            {
                return;
            }

            int pad = Scale(9);
            int height = Math.Min(255, TextRenderer.MeasureText("Ag", Font).Height + pad * 2);
            if (ItemHeight != height)
            {
                ItemHeight = height;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            UpdateItemHeight();
        }

        protected override void OnFontChanged(EventArgs e)
        {
            base.OnFontChanged(e);
            UpdateItemHeight();
        }

        protected override void OnDpiChangedAfterParent(EventArgs e)
        {
            base.OnDpiChangedAfterParent(e);
            UpdateItemHeight();
        }

        protected override void OnMeasureItem(MeasureItemEventArgs e)
        {
            base.OnMeasureItem(e);
            int line = TextRenderer.MeasureText("Ag", Font).Height;
            int height = line + Scale(12);
            if (e.Index >= 0 && e.Index < Items.Count && Items[e.Index] is RecordingKeyItem { GroupCaption: not null })
            {
                height += TextRenderer.MeasureText("Ag", CaptionFont ?? Font).Height + Scale(10);
            }

            e.ItemHeight = Math.Min(255, height);
        }

        protected override void OnDrawItem(DrawItemEventArgs e)
        {
            Graphics g = e.Graphics;
            bool edit = (e.State & DrawItemState.ComboBoxEdit) != 0;
            bool selected = (e.State & DrawItemState.Selected) != 0;
            bool highContrast = SystemInformation.HighContrast;
            RecordingKeyItem? item = e.Index >= 0 && e.Index < Items.Count ? Items[e.Index] as RecordingKeyItem : null;
            Rectangle bounds = e.Bounds;

            if (edit)
            {
                bool listening = mode == KeyCaptureMode.Listening;
                Color back = highContrast ? SystemColors.Window : listening ? AccentWashColor : SurfaceColor;
                Color fore = highContrast ? SystemColors.WindowText : listening ? AccentColor : InkColor;
                using (SolidBrush brush = new SolidBrush(back))
                {
                    g.FillRectangle(brush, bounds);
                }

                Rectangle textArea = new Rectangle(bounds.Left + Scale(10), bounds.Top, bounds.Width - Scale(14), bounds.Height);
                TextRenderer.DrawText(g, item?.Label ?? string.Empty, Font, textArea, Enabled ? fore : SystemColors.GrayText, Flags);
                return;
            }

            using (SolidBrush brush = new SolidBrush(highContrast ? SystemColors.Window : SurfaceColor))
            {
                g.FillRectangle(brush, bounds);
            }

            Rectangle row = bounds;
            if (item?.GroupCaption is string caption)
            {
                Font captionFont = CaptionFont ?? Font;
                int captionHeight = TextRenderer.MeasureText("Ag", captionFont).Height + Scale(10);
                Rectangle captionArea = new Rectangle(bounds.Left + Scale(10), bounds.Top + Scale(4), bounds.Width - Scale(14), captionHeight - Scale(4));
                using (Pen rule = new Pen(highContrast ? SystemColors.WindowText : RuleColor))
                {
                    g.DrawLine(rule, bounds.Left, bounds.Top, bounds.Right, bounds.Top);
                }

                TextRenderer.DrawText(g, caption, captionFont, captionArea, highContrast ? SystemColors.GrayText : MutedColor, Flags);
                row = new Rectangle(bounds.Left, bounds.Top + captionHeight, bounds.Width, bounds.Height - captionHeight);
            }

            Color itemFore = highContrast ? SystemColors.WindowText : InkColor;
            if (selected)
            {
                using SolidBrush highlight = new SolidBrush(highContrast ? SystemColors.Highlight : AccentWashColor);
                g.FillRectangle(highlight, row);
                itemFore = highContrast ? SystemColors.HighlightText : InkColor;
                if (!highContrast)
                {
                    using SolidBrush bar = new SolidBrush(AccentColor);
                    g.FillRectangle(bar, row.Left, row.Top, Math.Max(2, Scale(3)), row.Height);
                }
            }

            Rectangle itemText = new Rectangle(row.Left + Scale(IsInGroup(e.Index) ? 22 : 10), row.Top, row.Width - Scale(22), row.Height);
            TextRenderer.DrawText(g, item?.Label ?? string.Empty, Font, itemText, itemFore, Flags);
        }

        protected override bool IsInputKey(Keys keyData) => mode != KeyCaptureMode.Idle || base.IsInputKey(keyData);

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (mode == KeyCaptureMode.Idle)
            {
                return base.ProcessCmdKey(ref msg, keyData);
            }

            if ((msg.Msg != WM_KEYDOWN && msg.Msg != WM_SYSKEYDOWN) || mode == KeyCaptureMode.Settling)
            {
                return true;
            }

            // A key that was already down: auto-repeat, or the key that chose "press a key".
            if ((msg.LParam.ToInt64() & PreviousKeyState) != 0)
            {
                return true;
            }

            Keys key = keyData & Keys.KeyCode;
            if (key == Keys.ProcessKey)
            {
                // The IME took this press; ask it which key it was.
                key = (Keys)(int)(ImmGetVirtualKey(Handle) & 0xFF);
                if (key == Keys.None)
                {
                    return true;
                }
            }

            if (HotkeyGesture.IsNonKey(key))
            {
                // Stand-ins from Windows, the IME or other tools are not the key the user pressed.
                return true;
            }

            HotkeyModifiers modifiers = HotkeyModifiers.None;
            if ((keyData & Keys.Control) != 0) modifiers |= HotkeyModifiers.Control;
            if ((keyData & Keys.Alt) != 0) modifiers |= HotkeyModifiers.Alt;
            if ((keyData & Keys.Shift) != 0) modifiers |= HotkeyModifiers.Shift;
            if (NativeMethods.GetKeyState(NativeMethods.VK_LWIN) < 0 || NativeMethods.GetKeyState(NativeMethods.VK_RWIN) < 0)
            {
                modifiers |= HotkeyModifiers.Win;
            }

            if (key == Keys.Escape)
            {
                if (modifiers == HotkeyModifiers.None)
                {
                    CaptureCancelled?.Invoke(this, EventArgs.Empty);
                }
                else
                {
                    ProblemKey?.Invoke(this, KeyCaptureProblem.Esc);
                }
            }
            else if (key == Keys.Tab && (modifiers == HotkeyModifiers.None || modifiers == HotkeyModifiers.Shift))
            {
                TabOut?.Invoke(this, modifiers == HotkeyModifiers.None);
            }
            else if (key == Keys.None || HotkeyGesture.IsModifierKey(key))
            {
                ModifiersHeld?.Invoke(this, modifiers);
            }
            else if (IsImeKey(key))
            {
                ProblemKey?.Invoke(this, KeyCaptureProblem.ImeKey);
            }
            else if (modifiers == HotkeyModifiers.None && IsListKey(key))
            {
                ListKeyOut?.Invoke(this, EventArgs.Empty);
                if (mode == KeyCaptureMode.Idle)
                {
                    // Not swallowed: the list moves on from the restored selection.
                    return base.ProcessCmdKey(ref msg, keyData);
                }
            }
            else
            {
                GestureEntered?.Invoke(this, new HotkeyGesture(modifiers, key));
            }

            return true;
        }

        protected override void WndProc(ref Message m)
        {
            if (mode != KeyCaptureMode.Idle)
            {
                switch (m.Msg)
                {
                    case WM_KEYUP:
                    case WM_SYSKEYUP:
                        // Not passed on: no menu mode from Alt or F10.
                        KeyReleased?.Invoke(this, (Keys)(int)(m.WParam.ToInt64() & 0xFFFF));
                        return;
                    case WM_KEYDOWN:
                    case WM_SYSKEYDOWN:
                    case WM_CHAR:
                    case WM_SYSCHAR:
                    case WM_MOUSEWHEEL:
                        return;
                }
            }

            base.WndProc(ref m);
            if (m.Msg == WM_PAINT)
            {
                using Graphics g = CreateGraphics();
                PaintFrame(g);
            }
            else if ((m.Msg == WM_PRINT || m.Msg == WM_PRINTCLIENT) && m.WParam != IntPtr.Zero)
            {
                using Graphics g = Graphics.FromHdc(m.WParam);
                PaintFrame(g);
            }
        }

        /// <summary>The outline and chevron of the closed list, over the flat system frame (accent while listening).</summary>
        private void PaintFrame(Graphics g)
        {
            if (!IsHandleCreated || Width <= 4 || Height <= 4)
            {
                return;
            }

            bool listening = mode == KeyCaptureMode.Listening;
            bool highContrast = SystemInformation.HighContrast;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int button = Scale(30);
            Rectangle arrowArea = new Rectangle(Width - button, 1, button - 1, Height - 2);
            using (SolidBrush back = new SolidBrush(highContrast ? SystemColors.Window : listening ? AccentWashColor : SurfaceColor))
            {
                g.FillRectangle(back, arrowArea);
            }

            float cx = arrowArea.Left + arrowArea.Width / 2f;
            float cy = Height / 2f;
            float w = Scale(5);
            using (Pen chevron = new Pen(Enabled ? (highContrast ? SystemColors.WindowText : listening ? AccentColor : InkColor) : SystemColors.GrayText, Math.Max(1.5f, Scale(2) * 0.8f))
            { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                g.DrawLines(chevron, new[] { new PointF(cx - w, cy - w / 2), new PointF(cx, cy + w / 2), new PointF(cx + w, cy - w / 2) });
            }

            g.SmoothingMode = SmoothingMode.None;
            float thickness = listening || Focused ? Math.Max(2f, Scale(2)) : 1f;
            Color edge = highContrast ? (listening || Focused ? SystemColors.Highlight : SystemColors.WindowText)
                : listening ? AccentColor : Focused ? InkColor : FrameColor;
            using Pen frame = new Pen(edge, thickness) { Alignment = PenAlignment.Inset };
            g.DrawRectangle(frame, 0, 0, Width - 1, Height - 1);
        }

        protected override void OnGotFocus(EventArgs e)
        {
            base.OnGotFocus(e);
            Invalidate();
        }

        protected override void OnLostFocus(EventArgs e)
        {
            base.OnLostFocus(e);
            Invalidate();
        }

        private bool IsInGroup(int index)
        {
            for (int i = index; i >= 0; i--)
            {
                if (Items[i] is RecordingKeyItem { GroupCaption: not null })
                {
                    return true;
                }
            }

            return false;
        }

        private static bool IsListKey(Keys key)
        {
            return key == Keys.Up || key == Keys.Down || key == Keys.Prior || key == Keys.Next || key == Keys.Home || key == Keys.End;
        }

        /// <summary>Keys that switch the input method rather than type anything.</summary>
        internal static bool IsImeKey(Keys key)
        {
            int vk = (int)(key & Keys.KeyCode);
            return (vk >= 0x15 && vk <= 0x1A) || (vk >= 0x1C && vk <= 0x1F) || (vk >= 0xF0 && vk <= 0xF6);
        }

        private int Scale(int logical) => (int)Math.Round(logical * DeviceDpi / 96f);

        private const TextFormatFlags Flags = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis;

        [DllImport("imm32.dll")]
        private static extern uint ImmGetVirtualKey(IntPtr hWnd);
    }
}
