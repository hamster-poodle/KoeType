using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using System.Windows.Automation;
using System.Windows.Automation.Text;
using static System.Windows.Automation.Text.TextPatternRangeEndpoint;

namespace KoeType.Desktop;

// The recording owns a selection only until the first dispatch. Reconversion
// keeps just its start, and verifies the inserted text independently.
internal sealed class RecordingPosition
{
    public DictationRange Range { get; }
    private readonly int end;
    private readonly byte[] fingerprint;
    private int requested;

    private RecordingPosition(DictationRange range, int end, byte[] fingerprint)
    {
        Range = range;
        this.end = end;
        this.fingerprint = fingerprint;
    }

    public static RecordingPosition? Capture(TargetSnapshot target, FocusedElementInfo? original,
        AutomationElement? element = null, (int Start, int End)? initial = null)
    {
        var range = DictationRange.Capture(target, original, element, out int end, initial: initial);
        if (range == null) return null;
        var stamp = range.ReadPosition(end, out bool selected, out _);
        return (selected || initial.HasValue) && stamp != null ? new RecordingPosition(range, end, stamp) : null;
    }

    private bool Check(out bool selected, out TextPatternRange? wanted)
    {
        var stamp = Range.ReadPosition(end, out selected, out wanted);
        return stamp != null && fingerprint.AsSpan().SequenceEqual(stamp);
    }

    private volatile bool checkingDispatch;
    public bool CheckingDispatch => checkingDispatch;

    public bool CheckForDispatch()
    {
        checkingDispatch = true;
        return Check(out bool selected, out _) && selected;
    }

    public bool Restore(Func<bool> stillCurrent)
    {
        try
        {
            if (!stillCurrent() || !Check(out bool selected, out var wanted)) return false;
            if (selected) return stillCurrent();
            if (Interlocked.Exchange(ref requested, 1) != 0 ||
                !Range.SelectPosition(end, wanted, stillCurrent)) return false;

            // Chromium publishes the result asynchronously. Retry reads only.
            var elapsed = Stopwatch.StartNew();
            do
            {
                if (!stillCurrent() || !Check(out selected, out _)) return false;
                if (selected) return stillCurrent();
                if (wanted == null || elapsed.ElapsedMilliseconds >= 3500) return false;
                Thread.Sleep(10);
            } while (true);
        }
        catch (Exception) { return false; }
    }
}

internal sealed partial class DictationRange
{
    internal bool SelectPosition(int end, TextPatternRange? wanted, Func<bool> stillCurrent)
    {
        if (!Current() || !stillCurrent()) return false;
        if (native) return SetSelection(start, end);
        wanted!.Select();
        return true;
    }

    // Null means the target or the text cannot be verified. A different
    // selection alone is recoverable, even in the same focused field.
    internal byte[]? ReadPosition(int end, out bool selected, out TextPatternRange? wanted)
    {
        selected = false;
        wanted = null;
        try
        {
            if (!Current(out var element)) return null;
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            if (native)
            {
                if (!HashEdit(hash, end) || !Current() || !Selection(out int a, out int b)) return null;
                selected = a == start && b == end;
            }
            else
            {
                if (!AutomationDocument(element!, out var text, out var document)) return null;
                // Reconstruct both endpoints from this field using the same
                // provider character units as Offset, never UTF-16 lengths.
                wanted = document.Clone();
                if (start != 0 && wanted.MoveEndpointByUnit(Start, TextUnit.Character, start) != start) return null;
                var right = wanted;
                if (end != start)
                {
                    right = document.Clone();
                    if (right.MoveEndpointByUnit(Start, TextUnit.Character, end) != end ||
                        right.CompareEndpoints(Start, wanted, Start) <= 0) return null;
                }
                if (right.CompareEndpoints(Start, document, End) > 0 ||
                    wanted.CompareEndpoints(Start, document, Start) < 0) return null;
                wanted.MoveEndpointByRange(End, right, Start);
                if (!HashText(hash, document, end > 0 ? 1 : 0) || !Current() ||
                    !ReadSelection(element!, text, document, out var actual)) return null;
                ClampTrailingBoundary(document, actual);
                selected = wanted.CompareEndpoints(Start, actual, Start) == 0 &&
                    wanted.CompareEndpoints(End, actual, End) == 0;
            }
            return hash.GetHashAndReset();
        }
        catch (Exception) { return null; }
    }

    // Stream into the digest: no ValuePattern.Value, full-field buffer or
    // retained text. An equal-length edit inside a long selection matters too.
    private static bool HashText(IncrementalHash hash, TextPatternRange remaining, int minimumLength)
    {
        const int chunk = 4096;
        int step = chunk / 2;
        while (true)
        {
            var text = remaining.GetText(chunk + 2);
            if (text.Length <= chunk)
            {
                hash.AppendData(MemoryMarshal.AsBytes(text.AsSpan()));
                return text.Length >= minimumLength;
            }

            // A character unit can contain several UTF-16 code units. Only
            // advance past a block whose text is known to fit without clipping.
            var next = remaining.Clone();
            if (next.MoveEndpointByUnit(Start, TextUnit.Character, step) != step ||
                next.CompareEndpoints(Start, remaining, End) >= 0)
            {
                if ((step /= 2) == 0) return false;
                continue;
            }
            var block = remaining.Clone();
            block.MoveEndpointByRange(End, next, Start);
            text = block.GetText(chunk + 2);
            if (text.Length > chunk)
            {
                if ((step /= 2) == 0) return false;
                continue;
            }
            if (text.Length == 0 || next.CompareEndpoints(Start, remaining, Start) <= 0) return false;
            hash.AppendData(MemoryMarshal.AsBytes(text.AsSpan()));
            minimumLength -= text.Length;
            remaining = next;
        }
    }

    private bool HashEdit(IncrementalHash hash, int end)
    {
        const uint EM_GETLINECOUNT = 0xBA;
        if (!Query(WM_GETTEXTLENGTH, 0, out int length) || length < end) return false;
        hash.AppendData(BitConverter.GetBytes(length));
        if (length == 0) return true;
        if (!Query(EM_GETLINECOUNT, 0, out int lines) || lines < 1) return false;
        // RichEdit may count CRLF as one position, but two in WM_GETTEXTLENGTH.
        int minimumLength = length - (lines - 1);
        if (length > ushort.MaxValue)
        {
            // EM_GETLINE has a WORD-sized buffer. Prefer bounded UIA reads
            // for large documents, including a single long unwrapped line.
            var field = AutomationElement.FromHandle(Field);
            if (!Current() || field.Current.IsPassword || !field.Current.HasKeyboardFocus) return false;
            if (AutomationDocument(field, out _, out var document))
                return HashText(hash, document, minimumLength);
        }
        int previous = 0;
        for (int line = 0; line < lines; line++)
        {
            if (!Query(EM_LINEINDEX, line, out int first) || first < previous ||
                !Query(EM_LINELENGTH, first, out int count) || count < 0 || count > ushort.MaxValue) return false;
            // Soft wraps do not change the text. Preserve real line breaks.
            if (first > previous) hash.AppendData(BitConverter.GetBytes(first - previous));
            previous = checked(first + count);
            if (count == 0) continue;
            var buffer = new char[count];
            try
            {
                buffer[0] = (char)count;
                if (ReadLine(Field, EM_GETLINE, line, buffer, Flags, Timeout, out var copied) == IntPtr.Zero ||
                    copied.ToInt64() != count) return false;
                hash.AppendData(MemoryMarshal.AsBytes(buffer.AsSpan()));
            }
            finally { Array.Clear(buffer); }
        }
        return previous >= end && previous >= minimumLength &&
            Query(WM_GETTEXTLENGTH, 0, out int after) && length == after;
    }
}
