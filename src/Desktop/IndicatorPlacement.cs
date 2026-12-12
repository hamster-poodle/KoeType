using System;
using System.Drawing;
using System.Windows.Automation;
using System.Windows.Automation.Text;
using System.Windows.Forms;

namespace KoeType.Desktop
{
    /// <summary>Screen rectangles (physical px) describing where the user is typing. Positions only, never text.</summary>
    internal sealed record TypingAnchor(Rectangle? Field = null, Rectangle? Caret = null, bool Excluded = false);

    /// <summary>
    /// Decides where the recording mark appears when a recording starts:
    /// small input field → just above (left-aligned, 6 px gap), else just below;
    /// large document → just above/below the caret line when known;
    /// otherwise bottom centre of the target monitor's work area (8 px margin).
    /// All lengths are logical px scaled by the monitor DPI.
    /// </summary>
    internal static class IndicatorPlacement
    {
        public const int Width = 46;
        public const int Height = 26;
        public const int Gap = 6;
        public const int BottomMargin = 8;
        public const int SmallFieldMaxHeight = 160;
        private const int MaxCaretHeight = 200;

        /// <summary>Upper bound on how long the mark waits for UI Automation after the recording already started.</summary>
        public static readonly TimeSpan AnchorWait = TimeSpan.FromMilliseconds(300);

        /// <summary>Win32-only anchor: caret from GetGUIThreadInfo, field only for standard edit controls.</summary>
        public static TypingAnchor FromWin32(TargetSnapshot target)
        {
            if (target.IsEmpty || target.IsOwnProcess || target.InMenu)
            {
                return new TypingAnchor(Excluded: true);
            }

            IntPtr focus = target.FocusWindow;
            Rectangle? field = null;
            if (EditControlInsertion.IsStandardEdit(focus))
            {
                long style = NativeMethods.GetWindowLongPtr(focus, NativeMethods.GWL_STYLE).ToInt64();
                if ((style & (NativeMethods.ES_PASSWORD | NativeMethods.ES_READONLY)) != 0 ||
                    !NativeMethods.IsWindowVisible(focus) || !NativeMethods.IsWindowEnabled(focus))
                {
                    return new TypingAnchor(Excluded: true);
                }
                if (NativeMethods.GetWindowRect(focus, out NativeMethods.RECT rect))
                {
                    field = ToRectangle(rect);
                }
            }

            Rectangle? caret = null;
            IntPtr caretWindow = target.CaretWindow;
            if (target.CaretVisible && caretWindow != IntPtr.Zero && NativeMethods.IsWindowVisible(caretWindow)
                && (focus == IntPtr.Zero || caretWindow == focus || NativeMethods.IsChild(focus, caretWindow) || NativeMethods.IsChild(caretWindow, focus)))
            {
                caret = CaretToScreen(caretWindow, target.CaretClientRect);
            }

            return new TypingAnchor(field, caret);
        }

        /// <summary>True when Win32 alone already gives a trustworthy anchor, so UI Automation need not be waited for.</summary>
        public static bool IsDecisive(TypingAnchor win32, TargetSnapshot target)
        {
            return win32.Excluded || (win32.Field != null && Choose(win32, null, target) != null);
        }

        /// <summary>Runs on the UI Automation thread right after the guard query, on the same focused element.</summary>
        public static TypingAnchor? Probe(AutomationElement? element, FocusedElementInfo? info, TargetSnapshot target, bool preferCaret = false)
        {
            if (element == null || info == null)
            {
                return null;
            }

            bool textual = info.ControlTypeId == ControlType.Edit.Id || info.ControlTypeId == ControlType.Document.Id || info.HasTextPattern;
            if (!textual || info.ValueReadOnly == true || info.IsPassword || !info.IsEnabled)
            {
                return new TypingAnchor(Excluded: true);
            }

            try
            {
                AutomationElement.AutomationElementInformation current = element.Current;
                if (current.IsOffscreen || !BelongsToTarget(element, target))
                {
                    return new TypingAnchor(Excluded: true);
                }

                Rectangle? field = ToRectangle(current.BoundingRectangle);
                Rectangle? caret = null;
                if ((preferCaret || field == null || !IsSmall(field.Value)) && info.HasTextPattern
                    && element.TryGetCurrentPattern(TextPattern.Pattern, out object pattern) && pattern is TextPattern text)
                {
                    caret = CaretFromSelection(text);
                }

                return element.Current.HasKeyboardFocus ? new TypingAnchor(field, caret) : new TypingAnchor(Excluded: true);
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static bool BelongsToTarget(AutomationElement element, TargetSnapshot target)
        {
            uint processId = (uint)element.Current.ProcessId;
            NativeMethods.GetWindowThreadProcessId(target.FocusWindow, out uint focusProcessId);
            if (processId != 0 && (processId == target.ProcessId || processId == focusProcessId))
                return true;

            // A browser or WebView can expose its focused field through an embedded process.
            for (AutomationElement? node = element; node != null; node = TreeWalker.RawViewWalker.GetParent(node))
            {
                IntPtr window = new IntPtr(node.Current.NativeWindowHandle);
                if (window != IntPtr.Zero)
                    return window == target.Foreground || NativeMethods.IsChild(target.Foreground, window);
            }
            return false;
        }

        /// <summary>Picks the anchor rectangle (already clipped to the visible part of the target window), or null.</summary>
        public static Rectangle? Choose(TypingAnchor win32, TypingAnchor? uia, TargetSnapshot target, bool preferCaret = false)
        {
            if (win32.Excluded || uia?.Excluded == true)
                return null;

            TargetSnapshot now = TargetSnapshot.Capture();
            if (now.Foreground != target.Foreground || now.ProcessId != target.ProcessId || now.FocusWindow != target.FocusWindow || now.InMenu
                || NativeMethods.IsIconic(target.Foreground) || !NativeMethods.GetWindowRect(target.Foreground, out NativeMethods.RECT windowRect))
            {
                return null;
            }

            Rectangle window = ToRectangle(windowRect);
            Rectangle? field = Visible(uia?.Field, window) ?? Visible(win32.Field, window);
            Rectangle? caret = Visible(uia?.Caret, window) ?? Visible(win32.Caret, window);
            if (caret is Rectangle c && (Scaled(MaxCaretHeight, c) < c.Height || (field is Rectangle f && !f.IntersectsWith(c))))
            {
                caret = null;
            }

            if (preferCaret && caret.HasValue) return caret;
            if (field is Rectangle small && IsSmall(small))
            {
                return small;
            }

            return caret;
        }

        /// <summary>Final bounds and DPI scale for the mark.</summary>
        public static (Rectangle Bounds, float Scale) Compute(Rectangle? anchor, TargetSnapshot target)
        {
            if (anchor is Rectangle a)
            {
                Screen screen = Screen.FromRectangle(a);
                float scale = NativeMethods.GetScaleForPoint(a.Left + a.Width / 2, a.Top + a.Height / 2);
                Rectangle? placed = PlaceNear(a, screen.WorkingArea, scale);
                if (placed is Rectangle bounds)
                {
                    return (bounds, scale);
                }
            }

            Screen fallback = !target.IsEmpty ? Screen.FromHandle(target.Foreground) : Screen.FromPoint(Cursor.Position);
            Rectangle area = fallback.WorkingArea;
            float fallbackScale = NativeMethods.GetScaleForPoint(area.Left + area.Width / 2, area.Top + area.Height / 2);
            return (PlaceBottomCenter(area, fallbackScale), fallbackScale);
        }

        /// <summary>Just above the anchor (left-aligned), else just below; null when neither fits the work area.</summary>
        public static Rectangle? PlaceNear(Rectangle anchor, Rectangle workArea, float scale)
        {
            Rectangle visible = Rectangle.Intersect(anchor, workArea);
            if (visible.Width <= 0 || visible.Height <= 0)
            {
                return null;
            }

            int width = Scale(Width, scale);
            int height = Scale(Height, scale);
            int gap = Scale(Gap, scale);
            if (width > workArea.Width)
            {
                return null;
            }

            int x = Math.Clamp(visible.Left, workArea.Left, workArea.Right - width);
            int above = visible.Top - gap - height;
            if (above >= workArea.Top)
            {
                return new Rectangle(x, above, width, height);
            }

            int below = visible.Bottom + gap;
            if (below + height <= workArea.Bottom)
            {
                return new Rectangle(x, below, width, height);
            }

            return null;
        }

        public static Rectangle PlaceBottomCenter(Rectangle workArea, float scale)
        {
            int width = Scale(Width, scale);
            int height = Scale(Height, scale);
            return new Rectangle(workArea.Left + (workArea.Width - width) / 2, workArea.Bottom - Scale(BottomMargin, scale) - height, width, height);
        }

        private static Rectangle? CaretFromSelection(TextPattern text)
        {
            TextPatternRange[] selection = text.GetSelection();
            if (selection.Length == 0)
            {
                return null;
            }

            TextPatternRange range = selection[selection.Length - 1].Clone();
            range.MoveEndpointByRange(TextPatternRangeEndpoint.Start, range, TextPatternRangeEndpoint.End);
            if (CaretBounds(range) is Rectangle caret)
                return caret;

            // Some providers expose bounds only for the character next to the insertion point.
            range.ExpandToEnclosingUnit(TextUnit.Character);
            return CaretBounds(range);
        }

        private static Rectangle? CaretBounds(TextPatternRange range)
        {
            foreach (System.Windows.Rect rect in range.GetBoundingRectangles())
            {
                if (ToRectangle(rect, allowZeroWidth: true) is Rectangle r)
                    return new Rectangle(r.Left, r.Top, 1, r.Height);
            }
            return null;
        }

        private static Rectangle? CaretToScreen(IntPtr caretWindow, NativeMethods.RECT client)
        {
            int height = client.Bottom - client.Top;
            if (height <= 0 || client.Right < client.Left || client.Left < 0 || client.Top < 0)
            {
                return null;
            }

            // rcCaret is in hwndCaret's own logical client units (see GetGUIThreadInfo), while ClientToScreen and
            // GetClientRect answer in this PerMonitorV2 caller's physical pixels. Without the window's DPI the
            // raw value cannot be trusted, so the field or bottom-centre placement is used instead.
            uint windowDpi = NativeMethods.GetWindowDpi(caretWindow);
            float monitorDpi = NativeMethods.GetScaleForWindow(caretWindow) * 96f;
            if (windowDpi == 0 || monitorDpi <= 0)
            {
                return null;
            }

            NativeMethods.POINT origin = new NativeMethods.POINT();
            if (!NativeMethods.ClientToScreen(caretWindow, ref origin) || !NativeMethods.GetClientRect(caretWindow, out NativeMethods.RECT physicalClient))
            {
                return null;
            }

            float factor = monitorDpi / windowDpi;
            int left = origin.X + (int)Math.Round(client.Left * factor);
            int top = origin.Y + (int)Math.Round(client.Top * factor);
            int width = Math.Max(1, (int)Math.Round((client.Right - client.Left) * factor));
            Rectangle caret = new Rectangle(left, top, width, Math.Max(1, (int)Math.Round(height * factor)));

            // Sanity check in one coordinate space: the converted caret must start inside the physical client area.
            Rectangle clientOnScreen = new Rectangle(origin.X, origin.Y, physicalClient.Right - physicalClient.Left, physicalClient.Bottom - physicalClient.Top);
            Rectangle inflated = Rectangle.Inflate(clientOnScreen, 1, 1);
            return inflated.Contains(caret.Left, caret.Top) && caret.Bottom <= inflated.Bottom ? caret : null;
        }

        private static bool IsSmall(Rectangle field) => field.Height <= Scaled(SmallFieldMaxHeight, field);

        private static int Scaled(int logical, Rectangle at) =>
            Scale(logical, NativeMethods.GetScaleForPoint(at.Left + at.Width / 2, at.Top + at.Height / 2));

        private static int Scale(int logical, float scale) => (int)Math.Round(logical * scale);

        /// <summary>Part of the rectangle inside the target window and on some monitor; null if nothing usable is visible.</summary>
        private static Rectangle? Visible(Rectangle? rect, Rectangle window)
        {
            if (rect is not Rectangle r)
            {
                return null;
            }

            Rectangle clipped = Rectangle.Intersect(r, window);
            if (clipped.Width <= 0 || clipped.Height <= 0)
            {
                return null;
            }

            clipped = Rectangle.Intersect(clipped, Screen.FromRectangle(clipped).Bounds);
            return clipped.Width > 0 && clipped.Height > 0 ? clipped : null;
        }

        private static Rectangle ToRectangle(NativeMethods.RECT rect) =>
            Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom);

        private static Rectangle? ToRectangle(System.Windows.Rect rect, bool allowZeroWidth = false)
        {
            if (rect.IsEmpty || !double.IsFinite(rect.X) || !double.IsFinite(rect.Y) || !double.IsFinite(rect.Width) || !double.IsFinite(rect.Height)
                || (!allowZeroWidth && rect.Width == 0) || rect.Height <= 0
                || Math.Abs(rect.X) > 1e6 || Math.Abs(rect.Y) > 1e6 || rect.Width > 1e6 || rect.Height > 1e6)
            {
                return null;
            }

            int left = (int)Math.Floor(rect.Left);
            int top = (int)Math.Floor(rect.Top);
            return Rectangle.FromLTRB(left, top, Math.Max(left + 1, (int)Math.Ceiling(rect.Right)), Math.Max(top + 1, (int)Math.Ceiling(rect.Bottom)));
        }
    }
}
