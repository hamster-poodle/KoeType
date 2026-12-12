using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace KoeType.Desktop
{
    /// <summary>Chosen text, or null with the reason nothing may be typed.</summary>
    internal sealed record CandidateChoice(string? Text, string? Reason);

    /// <summary>
    /// The spelling choice for each dictionary match, one match at a time from the left. Each match starts on the
    /// recognised spelling, so Enter alone keeps it; Space steps through the rest of its group and wraps around.
    /// </summary>
    internal sealed class CandidateSession
    {
        private readonly int[] chosen;

        public CandidateSession(string text, IReadOnlyList<DictionaryMatch> matches)
        {
            if (matches.Count == 0) throw new ArgumentException("At least one match is required.", nameof(matches));
            Text = text;
            Matches = matches;
            chosen = new int[matches.Count];
        }

        public string Text { get; }

        public IReadOnlyList<DictionaryMatch> Matches { get; }

        /// <summary>The match being chosen; equals the match count once every match is confirmed.</summary>
        public int Current { get; private set; }

        /// <summary>Index into the current match's candidates; 0 (as recognised) is the default.</summary>
        public int Highlight => Done ? 0 : chosen[Current];

        public bool Done => Current >= Matches.Count;

        public int CandidateCount => Done ? 0 : Matches[Current].Candidates.Count;

        public string Candidate(int index) => Matches[Current].Candidates[index];

        public void Next(int step = 1)
        {
            if (!Done) chosen[Current] = (Highlight + step + CandidateCount) % CandidateCount;
        }

        public void Move(int step)
        {
            if (!Done) Current = (Current + step + Matches.Count) % Matches.Count;
        }

        /// <summary>Only identical source spellings in this recording, not every member of the dictionary group.</summary>
        public void ApplyToSameWord()
        {
            if (Done) return;
            string source = Matches[Current].Source;
            string spelling = Candidate(Highlight);
            for (int i = 0; i < Matches.Count; i++)
            {
                if (Matches[i].Source != source) continue;
                var options = Matches[i].Candidates;
                for (int j = 0; j < options.Count; j++)
                {
                    if (options[j] != spelling) continue;
                    chosen[i] = j;
                    break;
                }
            }
        }

        public void ConfirmAll() => Current = Matches.Count;

        /// <summary>Enter: keeps the highlighted candidate and moves to the next match. True when every match is chosen.</summary>
        public bool Confirm()
        {
            if (Done) return true;
            Current++;
            return Done;
        }

        public bool Choose(int candidate)
        {
            if (Done || candidate < 0 || candidate >= CandidateCount) return Done;
            chosen[Current] = candidate;
            return Confirm();
        }

        /// <summary>The text to type; only once every match has been chosen.</summary>
        public string Result => Done
            ? CorrectionDictionary.Compose(Text, Matches, chosen)
            : throw new InvalidOperationException("Not every match has been chosen.");

        /// <summary>
        /// Show edits on both sides of the current match, including choices made before moving back.
        /// </summary>
        public (string Before, string Current, string After) Preview()
        {
            if (Done) return (Result, string.Empty, string.Empty);
            string preview = CorrectionDictionary.Compose(Text, Matches, chosen);
            int start = Matches[Current].Start;
            for (int i = 0; i < Current; i++)
                start += Matches[i].Candidates[chosen[i]].Length - Matches[i].Source.Length;
            string word = Candidate(Highlight);
            return (preview[..start], word, preview[(start + word.Length)..]);
        }
    }

    /// <summary>
    /// A never-activated candidate window near the typing position. The target keeps its focus: picker keys are
    /// taken with RegisterHotKey only while the window is open, and Esc is the dictation's cancel key. Nothing is typed
    /// before every match is chosen, and the keys stay taken until they are released so no Enter reaches the target.
    /// </summary>
    internal sealed class CandidatePicker : Form
    {
        private const int WM_MOUSEACTIVATE = 0x0021;
        private const int MA_NOACTIVATE = 3;
        internal const int VK_SPACE = 0x20;
        internal const int VK_RETURN = 0x0D;
        private static readonly Keys[] PickerKeys =
        {
            Keys.Space, Keys.Enter, Keys.Tab, Keys.Up, Keys.Down, Keys.Left, Keys.Right,
            Keys.Shift | Keys.Tab, Keys.Shift | Keys.Enter, Keys.Control | Keys.Enter
        };
        private const float Pad = 10f, RowHeight = 28f, MinWidth = 220f, MaxPreviewChars = 18;

        private static readonly Color Back = Color.FromArgb(40, 45, 52);
        private static readonly Color Ink = Color.White;
        private static readonly Color Faint = Color.FromArgb(170, 178, 189);
        private static readonly Color Accent = Color.FromArgb(56, 116, 214);

        private readonly CandidateSession session;
        private readonly Func<bool> targetStillThere;
        private readonly Func<int, bool> keyDown;
        private readonly TaskCompletionSource<CandidateChoice> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly System.Windows.Forms.Timer watch = new System.Windows.Forms.Timer { Interval = 100 };
        private KeySink? keys;
        private CancellationTokenRegistration cancelRegistration;
        private Font? textFont, smallFont;
        private float scale = 1f;
        private Rectangle near;
        private bool finishing;

        internal CandidatePicker(CandidateSession session, Func<bool> targetStillThere, Func<int, bool>? keyDown = null)
        {
            this.session = session;
            this.targetStillThere = targetStillThere;
            this.keyDown = keyDown ?? NativeMethods.IsKeyDown;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Back;
            DoubleBuffered = true;
            AccessibleRole = AccessibleRole.List;
            watch.Tick += (_, _) =>
            {
                if (!finishing && !this.targetStillThere())
                    Finish(new CandidateChoice(null, "入力先が変わったため、入力していません。"));
            };
            UpdateName();
        }

        internal CandidateSession Session => session;

        /// <summary>All picker keys are held by this window.</summary>
        internal bool KeysTaken => keys?.Taken == true;

        /// <summary>
        /// Asks for the spelling of every match in <paramref name="text"/> and returns the text to type, or null and why
        /// nothing may be typed (cancelled, the target lost its focus, keys left held). Runs on the UI thread.
        /// </summary>
        public static Task<CandidateChoice> ChooseAsync(string text, IReadOnlyList<DictionaryMatch> matches, Rectangle near, float scale,
            TargetSnapshot target, CancellationToken cancellation)
        {
            var picker = new CandidatePicker(new CandidateSession(text, matches), () => StillTarget(target));
            return picker.RunAsync(near, scale, cancellation);
        }

        internal static bool StillTarget(TargetSnapshot start)
        {
            TargetSnapshot now = TargetSnapshot.Capture();
            return now.Foreground == start.Foreground && now.ProcessId == start.ProcessId && !now.InMenu &&
                (start.FocusWindow == IntPtr.Zero || now.FocusWindow == start.FocusWindow);
        }

        internal Task<CandidateChoice> RunAsync(Rectangle near, float monitorScale, CancellationToken cancellation)
        {
            if (cancellation.IsCancellationRequested)
            {
                Dispose();
                return Task.FromResult(new CandidateChoice(null, "取り消したため、入力していません。"));
            }

            this.near = near;
            scale = monitorScale > 0 ? monitorScale : 1f;
            textFont = new Font(SystemFonts.MessageBoxFont?.FontFamily ?? FontFamily.GenericSansSerif, 15f * scale, GraphicsUnit.Pixel);
            smallFont = new Font(textFont.FontFamily, 12f * scale, GraphicsUnit.Pixel);
            keys = new KeySink(this);
            if (!keys.Taken)
            {
                DesktopLog.Info("候補選択キーを登録できませんでした。");
                Finish(new CandidateChoice(null, "入力していません。"));
                return completion.Task;
            }
            cancelRegistration = cancellation.Register(() =>
            {
                if (IsDisposed) return;
                if (InvokeRequired) BeginInvoke(new Action(Cancelled));
                else Cancelled();
            });

            Bounds = Place(near, Measure());
            Show();
            watch.Start();
            return completion.Task;
        }

        private void Cancelled() => Finish(new CandidateChoice(null, "取り消したため、入力していません。"));

        internal void OnKey(int vk)
        {
            if (finishing) return;
            if (!targetStillThere())
            {
                Finish(new CandidateChoice(null, "入力先が変わったため、入力していません。"));
                return;
            }
            switch ((Keys)vk)
            {
                case Keys.Space:
                case Keys.Down: session.Next(); break;
                case Keys.Up: session.Next(-1); break;
                case Keys.Tab:
                case Keys.Right: session.Move(1); break;
                case Keys.Shift | Keys.Tab:
                case Keys.Left: session.Move(-1); break;
                case Keys.Shift | Keys.Enter: session.ApplyToSameWord(); break;
                case Keys.Control | Keys.Enter:
                    session.ConfirmAll();
                    _ = CompleteAsync();
                    return;
                case Keys.Enter:
                    if (session.Confirm()) { _ = CompleteAsync(); return; }
                    break;
                default: return;
            }
            Changed();
        }

        internal void Pick(int candidate)
        {
            if (finishing) return;
            if (session.Choose(candidate)) _ = CompleteAsync();
            else Changed();
        }

        private void Changed()
        {
            UpdateName();
            Size size = Measure();
            if (size != Size) Bounds = Place(near, size);
            Invalidate();
            if (IsHandleCreated) AccessibilityNotifyClients(AccessibleEvents.NameChange, -1);
        }

        /// <summary>Keep the picker keys until release so the target cannot receive a repeated keystroke.</summary>
        private async Task CompleteAsync()
        {
            finishing = true;
            Hide();
            long started = Environment.TickCount64;
            while (Array.Exists(PickerKeys, key => keyDown((int)(key & Keys.KeyCode))))
            {
                if (completion.Task.IsCompleted) return;
                if (Environment.TickCount64 - started > 8000)
                {
                    Finish(new CandidateChoice(null, "キーが押されたため、入力していません。"));
                    return;
                }
                await Task.Delay(15).ConfigureAwait(true);
            }

            if (!targetStillThere())
            {
                Finish(new CandidateChoice(null, "入力先が変わったため、入力していません。"));
                return;
            }
            Finish(new CandidateChoice(session.Result, null));
        }

        private void Finish(CandidateChoice choice)
        {
            finishing = true;
            if (!completion.TrySetResult(choice)) return;
            watch.Stop();
            cancelRegistration.Dispose();
            keys?.Dispose();
            keys = null;
            Hide();
            Dispose();
        }

        private void UpdateName()
        {
            string title = UiLanguage.Text("desktop.candidates.title", "変換候補", "Choose spelling");
            Text = session.Done ? "KoeType — " + title : "KoeType — " + title + ": " + session.Candidate(session.Highlight);
            AccessibleName = Text;
        }

        private static string AsHeard => UiLanguage.Text("desktop.candidates.asHeard", "そのまま", "as heard");

        private string Hint => (session.Matches.Count > 1 ? "←→ / Tab　" : "") + "↑↓ / " +
            UiLanguage.Text("desktop.candidates.hint", "Space 次の候補　Enter 決定　Esc 取消", "Space next · Enter choose · Esc cancel");

        private string Counter => session.Matches.Count > 1 ? $"{session.Current + 1}/{session.Matches.Count}" : string.Empty;

        private (string Before, string Current, string After) ShortPreview()
        {
            var (before, current, after) = session.Preview();
            if (before.Length > MaxPreviewChars) before = "…" + before[^(int)MaxPreviewChars..];
            if (after.Length > MaxPreviewChars) after = after[..(int)MaxPreviewChars] + "…";
            return (before, current, after);
        }

        private int S(float logical) => (int)Math.Round(logical * scale);

        private Size Measure()
        {
            if (textFont == null || smallFont == null || session.Done) return Size;
            var (before, current, after) = ShortPreview();
            int width = TextWidth(before, textFont) + TextWidth(current, textFont) + TextWidth(after, textFont);
            for (int i = 0; i < session.CandidateCount; i++)
                width = Math.Max(width, S(24) + TextWidth(session.Candidate(i), textFont) + (i == 0 ? S(8) + TextWidth(AsHeard, smallFont) : 0));
            width = Math.Max(width, TextWidth(Hint, smallFont) + S(12) + TextWidth(Counter, smallFont));
            width = Math.Max(width + S(Pad) * 2, S(MinWidth));
            int height = S(Pad) * 2 + S(RowHeight) * (session.CandidateCount + 1) + S(22);
            return new Size(width, height);
        }

        private static int TextWidth(string text, Font font) =>
            text.Length == 0 ? 0 : TextRenderer.MeasureText(text, font, Size.Empty, Flags).Width;

        private const TextFormatFlags Flags = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter;

        /// <summary>Its bottom on the recording mark's bottom (the mark sits above the typing line), else its top on the mark's top.</summary>
        internal static Rectangle Place(Rectangle near, Size size)
        {
            Rectangle area = Screen.FromRectangle(near).WorkingArea;
            int x = Math.Clamp(near.Left, area.Left, Math.Max(area.Left, area.Right - size.Width));
            int y = near.Bottom - size.Height;
            if (y < area.Top) y = near.Top;
            y = Math.Clamp(y, area.Top, Math.Max(area.Top, area.Bottom - size.Height));
            return new Rectangle(x, y, size.Width, size.Height);
        }

        private Rectangle CandidateRow(int index) =>
            new Rectangle(S(Pad) / 2, S(Pad) + S(RowHeight) * (index + 1), ClientSize.Width - S(Pad), S(RowHeight));

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (textFont == null || smallFont == null || session.Done) return;
            Graphics g = e.Graphics;
            int pad = S(Pad);
            var (before, current, after) = ShortPreview();
            int x = pad;
            var line = new Rectangle(0, pad, 0, S(RowHeight));
            void Draw(string text, Font font, Color color, ref int left, Rectangle row)
            {
                int width = TextWidth(text, font);
                TextRenderer.DrawText(g, text, font, new Rectangle(left, row.Top, width + 1, row.Height), color, Flags);
                left += width;
            }

            Draw(before, textFont, Faint, ref x, line);
            int currentLeft = x;
            Draw(current, textFont, Ink, ref x, line);
            using (var underline = new Pen(Accent, Math.Max(2f, 2f * scale)))
                g.DrawLine(underline, currentLeft, line.Bottom - S(4), x, line.Bottom - S(4));
            Draw(after, textFont, Faint, ref x, line);

            for (int i = 0; i < session.CandidateCount; i++)
            {
                Rectangle row = CandidateRow(i);
                if (i == session.Highlight)
                {
                    using var fill = new SolidBrush(Accent);
                    g.FillRectangle(fill, row);
                }
                int left = row.Left + pad / 2;
                Draw((i + 1).ToString(), smallFont, i == session.Highlight ? Ink : Faint, ref left, row);
                left = row.Left + S(24);
                Draw(session.Candidate(i), textFont, Ink, ref left, row);
                if (i == 0)
                {
                    left += S(8);
                    Draw(AsHeard, smallFont, i == session.Highlight ? Ink : Faint, ref left, row);
                }
            }

            var hint = new Rectangle(pad, pad + S(RowHeight) * (session.CandidateCount + 1), ClientSize.Width - pad * 2, S(22));
            TextRenderer.DrawText(g, Hint, smallFont, hint, Faint, Flags | TextFormatFlags.Left);
            TextRenderer.DrawText(g, Counter, smallFont, hint, Faint, Flags | TextFormatFlags.Right);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            for (int i = 0; i < session.CandidateCount; i++)
            {
                if (CandidateRow(i).Contains(e.Location))
                {
                    Pick(i);
                    return;
                }
            }
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var parameters = base.CreateParams;
                parameters.ExStyle |= NativeMethods.WS_EX_TOPMOST | NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE;
                return parameters;
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_MOUSEACTIVATE)
            {
                m.Result = new IntPtr(MA_NOACTIVATE);
                return;
            }
            base.WndProc(ref m);
        }

        protected override void OnDpiChanged(DpiChangedEventArgs e)
        {
            // Sized for the target's monitor already; Windows' suggestion would scale it twice.
            e.Cancel = true;
            base.OnDpiChanged(e);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            NativeMethods.TryRoundCorners(Handle);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                completion.TrySetResult(new CandidateChoice(null, "取り消したため、入力していません。"));
                watch.Dispose();
                cancelRegistration.Dispose();
                keys?.Dispose();
                keys = null;
                textFont?.Dispose();
                smallFont?.Dispose();
            }
            base.Dispose(disposing);
        }

        /// <summary>Temporary unmodified hotkeys, registered on a message-only window.</summary>
        private sealed class KeySink : NativeWindow, IDisposable
        {
            private const int FirstId = 0x4B10;
            private readonly CandidatePicker owner;
            private int registered;

            public KeySink(CandidatePicker owner)
            {
                this.owner = owner;
                CreateHandle(new CreateParams { Caption = "KoeType.Candidates", Parent = NativeMethods.HWND_MESSAGE });
                foreach (Keys chord in PickerKeys)
                {
                    uint modifiers = NativeMethods.MOD_NOREPEAT;
                    if ((chord & Keys.Shift) != 0) modifiers |= NativeMethods.MOD_SHIFT;
                    if ((chord & Keys.Control) != 0) modifiers |= NativeMethods.MOD_CONTROL;
                    if (!NativeMethods.RegisterHotKey(Handle, FirstId + registered, modifiers, (uint)(chord & Keys.KeyCode))) break;
                    registered++;
                }
            }

            public bool Taken => registered == PickerKeys.Length;

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == NativeMethods.WM_HOTKEY)
                {
                    int index = m.WParam.ToInt32() - FirstId;
                    if ((uint)index < registered) owner.OnKey((int)PickerKeys[index]);
                    return;
                }
                base.WndProc(ref m);
            }

            public void Dispose()
            {
                if (Handle == IntPtr.Zero) return;
                while (registered > 0) NativeMethods.UnregisterHotKey(Handle, FirstId + --registered);
                DestroyHandle();
            }
        }
    }
}
