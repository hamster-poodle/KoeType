using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation;
using System.Windows.Automation.Text;
using static System.Windows.Automation.Text.TextPatternRangeEndpoint;

namespace KoeType.Desktop;

// Keep positions, never a copy of the field or a live UIA range (providers
// can move both endpoints when the text changes). Readbacks are independent.
internal sealed partial class DictationRange
{
    private readonly TargetSnapshot target;
    private readonly FocusedElementInfo? original;
    private readonly bool native;
    private readonly int start;
    private int ownedLength;
    private readonly object release = new();
    private IntPtr Field => target.FocusWindow;

    private DictationRange(TargetSnapshot target, FocusedElementInfo? original, bool native, int start)
    {
        this.target = target;
        this.original = original;
        this.native = native;
        this.start = start;
    }

    public static DictationRange? Capture(TargetSnapshot target, FocusedElementInfo? original) =>
        Capture(target, original, null, out _, bothEndpoints: false);

    // Only ask for offsets on the hotkey thread. A busy editor must not
    // hold up the microphone for a normal cross-process message timeout.
    internal static (int Start, int End)? OpeningSelection(TargetSnapshot target)
    {
        return Selection(target.FocusWindow, out int a, out int b, 16) ? (a, b) : null;
    }

    internal static DictationRange? Capture(TargetSnapshot target, FocusedElementInfo? original,
        AutomationElement? opening, out int end, bool bothEndpoints = true,
        (int Start, int End)? initial = null)
    {
        end = -1;
        try
        {
            if (original is { IsPassword: true } or { IsEnabled: false } or { ValueReadOnly: true })
                return null;
            bool native = EditControlInsertion.IsStandardEdit(target.FocusWindow);
            var probe = new DictationRange(target, original, native, 0);
            if (!probe.Current(out var element)) return null;
            int offset;
            if (native)
            {
                if (initial.HasValue) (offset, end) = initial.Value;
                else if (!probe.Selection(out offset, out end)) return null;
            }
            else
            {
                if (opening != null && !opening.Equals(element)) return null;
                if (!AutomationSelection(opening ?? element!, out _, out var document, out var selection)) return null;
                // A caret on the provider's trailing boundary is the end of
                // this field, even when it sorts just after DocumentRange.End.
                ClampTrailingBoundary(document, selection);
                offset = Offset(document, selection, Start);
                if (offset < 0) return null;
                if (bothEndpoints)
                {
                    end = selection.CompareEndpoints(Start, selection, End) == 0
                        ? offset : Offset(document, selection, End);
                    if (end < offset) return null;
                }
            }
            return probe.Current() ? new DictationRange(target, original, native, offset) : null;
        }
        catch (Exception) { return null; }
    }

    private static void ClampTrailingBoundary(TextPatternRange document, TextPatternRange selection)
    {
        if (selection.CompareEndpoints(Start, document, End) > 0)
            selection.MoveEndpointByRange(Start, document, End);
        if (selection.CompareEndpoints(End, document, End) > 0)
            selection.MoveEndpointByRange(End, document, End);
    }

    // A WebView contenteditable can move a range past the start of its own
    // document and into a neighbouring control. Count forward from *this*
    // document, using the same provider units as Verify (including emoji).
    // Never read the text before the caret.
    private static int Offset(TextPatternRange document, TextPatternRange selection, TextPatternRangeEndpoint endpoint)
    {
        if (document.CompareEndpoints(Start, selection, endpoint) == 0) return 0;
        int low = 0, high = 1;
        while (true)
        {
            var test = document.Clone();
            int moved = test.MoveEndpointByUnit(Start, TextUnit.Character, high);
            int order = test.CompareEndpoints(Start, selection, endpoint);
            if (order == 0) return moved;
            if (order > 0) break;
            if (moved != high) return -1;
            low = high;
            high = checked(2 * high);
        }
        while (high - low > 1)
        {
            int mid = low + (high - low) / 2;
            var test = document.Clone();
            if (test.MoveEndpointByUnit(Start, TextUnit.Character, mid) != mid) return -1;
            int order = test.CompareEndpoints(Start, selection, endpoint);
            if (order == 0) return mid;
            if (order < 0) low = mid;
            else high = mid;
        }
        return -1;
    }

    public bool Matches(string expected) => Verify(expected, false, out _);

    public async Task<bool> MatchesAsync(string expected, bool followedByTyping = false)
    {
        try
        {
            return await Task.Run(() => Verify(expected, false, out _, followedByTyping)).WaitAsync(TimeSpan.FromSeconds(1));
        }
        catch (TimeoutException) { return false; }
    }

    public bool Select(string expected, int newLength, Func<bool> stillCurrent)
    {
        try
        {
            if (!stillCurrent() || !Verify(expected, false, out var range)) return false;
            // A truncated replacement could destroy the end of the previous
            // spelling. Check the native control's edit limit before selecting.
            if (native && newLength > expected.Length &&
                (!Query(EM_GETLIMITTEXT, 0, out int limit) || !Query(WM_GETTEXTLENGTH, 0, out int length) ||
                length < start + expected.Length || (long)length + newLength - expected.Length > limit)) return false;
            Volatile.Write(ref ownedLength, expected.Length);
            if (!stillCurrent()) { Volatile.Write(ref ownedLength, 0); return false; }
            bool dispatched = true;
            if (native) dispatched = SetSelection(start, checked(start + expected.Length));
            else range!.Select();
            if (dispatched)
            {
                // Select can return before the browser publishes its new selection
                // to UI Automation. Send the request once and observe its result.
                var elapsed = Stopwatch.StartNew();
                do
                {
                    if (Volatile.Read(ref ownedLength) == 0) return false;
                    if (IsSelected(expected))
                    {
                        if (stillCurrent()) return true;
                        break;
                    }
                    if (native || elapsed.ElapsedMilliseconds >= 3500 || !Current()) break;
                    Thread.Sleep(10);
                } while (true);
            }
        }
        catch (Exception) { }
        RestoreCaret(expected);
        return false;
    }

    public bool IsSelected(string expected) =>
        Volatile.Read(ref ownedLength) == expected.Length && Verify(expected, true, out _);

    public void EndEdit() => Volatile.Write(ref ownedLength, 0);

    public void RestoreCaret(string expected)
    {
        lock (release)
        {
            if (ownedLength != expected.Length || !Verify(expected, true, out var range)) return;
            Collapse(expected, range);
            Volatile.Write(ref ownedLength, 0);
        }
    }

    public void Interrupt(string expected)
    {
        // If a printable key coincides with our temporary selection, collapse
        // it before the original key reaches the editor. Never synthesize the
        // user's key. The hook cannot wait indefinitely for an unresponsive app.
        if (Volatile.Read(ref ownedLength) == 0) return;
        var elapsed = Stopwatch.StartNew();
        Task.Run(() =>
        {
            // The DOM can already have our selection before UIA reports it.
            while (Volatile.Read(ref ownedLength) == expected.Length && elapsed.ElapsedMilliseconds < 200)
            {
                RestoreCaret(expected);
                if (native || Volatile.Read(ref ownedLength) == 0 || !Current()) break;
                Thread.Sleep(5);
            }
        }).Wait(200);
    }

    private void Collapse(string expected, TextPatternRange? range)
    {
        try
        {
            if (native)
            {
                int end = checked(start + expected.Length);
                SetSelection(end, end);
            }
            else
            {
                range!.MoveEndpointByRange(Start, range, End);
                if (!Current()) return;
                range.Select();
                var elapsed = Stopwatch.StartNew();
                while (!Matches(expected) && elapsed.ElapsedMilliseconds < 250 && Current()) Thread.Sleep(5);
            }
        }
        catch (Exception) { }
    }

    private bool Verify(string expected, bool selected, out TextPatternRange? range, bool followedByTyping = false)
    {
        range = null;
        try
        {
            if (string.IsNullOrEmpty(expected) || !Current(out var element)) return false;
            if (native)
            {
                int end = checked(start + expected.Length);
                if (followedByTyping)
                    return Selection(out int left, out int right) && left == right && left >= end &&
                        NativeTextEquals(expected) && Current();
                int from = selected ? start : end;
                return Selection(out int a, out int b) && a == from && b == end &&
                    NativeTextEquals(expected) && Current() &&
                    Selection(out a, out b) && a == from && b == end;
            }

            if (!AutomationSelection(element!, out var text, out var document, out var selection)) return false;
            if (!selected && selection.CompareEndpoints(Start, selection, End) != 0) return false;
            var span = selection.Clone();
            span.MoveEndpointByRange(Start, document, Start);
            if (start != 0 && span.MoveEndpointByUnit(Start, TextUnit.Character, start) != start) return false;
            if (span.CompareEndpoints(Start, span, End) >= 0 ||
                span.CompareEndpoints(End, selection, End) != 0 ||
                (selected && span.CompareEndpoints(Start, selection, Start) != 0)) return false;
            // After typing, check just the dictated span for History. This
            // read-only check can never authorize another selection.
            if (followedByTyping) return span.GetText(expected.Length) == expected && Current();
            // One extra code unit detects a caret beyond a matching prefix.
            if (span.GetText(checked(expected.Length + 1)) != expected || !Current()) return false;
            var after = text.GetSelection();
            if (after.Length != 1 || !selection.Compare(after[0])) return false;
            if (span.CompareEndpoints(End, document, End) > 0)
                span.MoveEndpointByRange(End, document, End);
            range = span;
            return true;
        }
        catch (Exception) { return false; }
    }

    private bool Current() => Current(out _);

    private bool Current(out AutomationElement? element)
    {
        element = null;
        var now = TargetSnapshot.Capture();
        if (now.FocusWindow != Field) return false;
        FocusedElementInfo? current = null;
        if (!native)
        {
            current = FocusedElementInfo.Query(out element);
            if (current is not { HasKeyboardFocus: true, IsPassword: false, IsEnabled: true } ||
                original == null || !original.SameElementAs(current) || current.ValueReadOnly == true) return false;
        }
        if (TargetGuard.Check(target, original, now, current) != null) return false;
        if (!native) return true;
        long style = NativeMethods.GetWindowLongPtr(Field, NativeMethods.GWL_STYLE).ToInt64();
        return style != 0 && (style & (NativeMethods.ES_PASSWORD | NativeMethods.ES_READONLY)) == 0 &&
            NativeMethods.IsWindowEnabled(Field) && NativeMethods.IsWindowVisible(Field) &&
            EditControlInsertion.IsStandardEdit(Field) &&
            Query(EM_GETPASSWORDCHAR, 0, out int mask) && mask == 0;
    }

    private static bool AutomationSelection(AutomationElement element, out TextPattern text,
        out TextPatternRange document, out TextPatternRange selection)
    {
        selection = null!;
        return AutomationDocument(element, out text, out document) &&
            ReadSelection(element, text, document, out selection);
    }

    private static bool AutomationDocument(AutomationElement element, out TextPattern text, out TextPatternRange document)
    {
        text = null!;
        document = null!;
        if (!element.TryGetCurrentPattern(TextPattern.Pattern, out var pattern) ||
            pattern is not TextPattern provider || provider.SupportedTextSelection == SupportedTextSelection.None)
            return false;
        text = provider;
        document = text.DocumentRange;
        return true;
    }

    private static bool ReadSelection(AutomationElement element, TextPattern text, TextPatternRange document,
        out TextPatternRange selection)
    {
        selection = null!;
        var ranges = text.GetSelection();
        if (ranges.Length != 1) return false;
        selection = ranges[0];
        if (selection.CompareEndpoints(Start, document, Start) < 0) return false;
        if (selection.CompareEndpoints(End, document, End) <= 0) return true;

        // Chromium can represent the end caret with an extra boundary after
        // the final text node. Accept only a zero-text gap in this same edit
        // control, one character step back and forward from the document end.
        var enclosing = selection.GetEnclosingElement();
        // A contenteditable caret can belong to the editor's final text node.
        if (!element.Equals(enclosing) && (enclosing.Current.ControlType != ControlType.Text ||
            !element.Equals(TreeWalker.RawViewWalker.GetParent(enclosing)))) return false;
        var gap = selection.Clone();
        gap.MoveEndpointByRange(Start, document, End);
        if (gap.GetText(1) != "") return false;
        gap.MoveEndpointByRange(Start, selection, End);
        return gap.MoveEndpointByUnit(Start, TextUnit.Character, -1) == -1 &&
            gap.MoveEndpointByUnit(Start, TextUnit.Character, 1) == 1 &&
            gap.CompareEndpoints(Start, document, End) == 0;
    }

    // EM_GETLINE is marshalled across processes. Unlike EM_GETTEXTRANGE it
    // needs no target-process pointer. Request only through the last required
    // character of each display line; never fetch the whole document.
    private bool NativeTextEquals(string expected)
    {
        int done = 0;
        while (done < expected.Length)
        {
            int position = checked(start + done);
            if (!Query(EM_LINEFROMCHAR, position, out int line) || line < 0 ||
                !Query(EM_LINEINDEX, line, out int first) || first < 0 || first > position ||
                !Query(EM_LINELENGTH, position, out int length) || length <= 0) return false;
            int skip = position - first;
            int count = Math.Min(length - skip, expected.Length - done);
            if (count <= 0 || skip + count > ushort.MaxValue) return false;
            char[] buffer = new char[skip + count];
            try
            {
                buffer[0] = (char)buffer.Length;
                if (ReadLine(Field, EM_GETLINE, line, buffer, Flags, Timeout, out var copied) == IntPtr.Zero ||
                    copied.ToInt64() != buffer.Length ||
                    !expected.AsSpan(done, count).SequenceEqual(buffer.AsSpan(skip))) return false;
            }
            finally { Array.Clear(buffer); }
            done += count;
        }
        return true;
    }

    private bool Selection(out int a, out int b) => Selection(Field, out a, out b, Timeout);

    private static bool Selection(IntPtr field, out int a, out int b, uint timeout)
    {
        a = b = -1;
        if (GetSelection(field, EM_GETSEL, ref a, ref b, Flags, timeout, out var result) == IntPtr.Zero)
            return false;
        int packed = unchecked((int)result.ToInt64());
        if (packed != -1)
        {
            a = packed & 0xffff;
            b = (int)((uint)packed >> 16);
        }
        return a >= 0 && a <= b;
    }

    private bool SetSelection(int a, int b) =>
        Message(Field, EM_SETSEL, a, b, Flags, Timeout, out _) != IntPtr.Zero;

    private bool Query(uint message, int argument, out int value)
    {
        var ok = Message(Field, message, argument, 0, Flags, Timeout, out var result);
        value = unchecked((int)result.ToInt64());
        return ok != IntPtr.Zero;
    }

    private const uint EM_GETSEL = 0xB0, EM_SETSEL = 0xB1, EM_LINEINDEX = 0xBB,
        EM_LINELENGTH = 0xC1, EM_GETLINE = 0xC4, EM_LINEFROMCHAR = 0xC9, EM_GETPASSWORDCHAR = 0xD2,
        WM_GETTEXTLENGTH = 0xE, EM_GETLIMITTEXT = 0xD5;
    private const uint Flags = 0x0002 | 0x0020; // SMTO_ABORTIFHUNG | SMTO_ERRORONEXIT
    private const uint Timeout = 1000;

    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW")]
    private static extern IntPtr Message(IntPtr hwnd, uint msg, IntPtr w, IntPtr l, uint flags, uint timeout, out IntPtr result);

    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW")]
    private static extern IntPtr GetSelection(IntPtr hwnd, uint msg, ref int w, ref int l, uint flags, uint timeout, out IntPtr result);

    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", CharSet = CharSet.Unicode)]
    private static extern IntPtr ReadLine(IntPtr hwnd, uint msg, IntPtr w, [In, Out] char[] l, uint flags, uint timeout, out IntPtr result);
}
