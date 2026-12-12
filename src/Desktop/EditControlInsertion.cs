using System;
using System.Runtime.InteropServices;

namespace KoeType.Desktop
{
    internal enum EditInsertStatus
    {
        /// <summary>No edit was dispatched. A different insertion method may be tried.</summary>
        NotApplicable,
        Inserted,
        Partial,
        Refused,
        Unknown,
    }

    internal readonly struct EditInsertResult
    {
        public EditInsertResult(EditInsertStatus status, int inserted = 0, string? reason = null)
        {
            Status = status;
            Inserted = inserted;
            Reason = reason;
        }

        public EditInsertStatus Status { get; }

        public int Inserted { get; }

        public string? Reason { get; }
    }

    /// <summary>
    /// Standard Win32 Edit / RichEdit: one undoable EM_REPLACESEL at the current selection, outside the IME.
    /// The selection afterwards tells whether the whole string went in.
    /// </summary>
    internal static class EditControlInsertion
    {
        private const uint EM_GETSEL = 0x00B0;
        private const uint EM_REPLACESEL = 0x00C2;
        private const uint WM_GETTEXTLENGTH = 0x000E;
        private const uint SMTO_ABORTIFHUNG = 0x0002;
        private const uint SMTO_ERRORONEXIT = 0x0020;
        private const int GWL_STYLE = -16;
        private const long ES_PASSWORD = 0x0020;
        private const long ES_READONLY = 0x0800;
        private const uint QueryTimeoutMs = 1000;
        private const uint ReplaceTimeoutMs = 3000;

        public static bool IsStandardEdit(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero)
            {
                return false;
            }

            string name = NativeMethods.GetWindowClassName(hwnd);
            return string.Equals(name, "Edit", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("RichEdit", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("WindowsForms10.EDIT.", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("WindowsForms10.RichEdit", StringComparison.OrdinalIgnoreCase);
        }

        public static EditInsertResult TryReplaceSelection(IntPtr hwnd, string text, Func<string?>? preflight = null, Action? onInputDispatched = null)
        {
            long style = GetWindowLongPtr(hwnd, GWL_STYLE).ToInt64();
            if ((style & ES_PASSWORD) != 0)
            {
                return new EditInsertResult(EditInsertStatus.Refused, 0, "パスワード欄には入力しません。");
            }

            if ((style & ES_READONLY) != 0)
            {
                return new EditInsertResult(EditInsertStatus.Refused, 0, "選ばれている欄は読み取り専用です。");
            }

            if (!IsWindowEnabled(hwnd))
            {
                return new EditInsertResult(EditInsertStatus.Refused, 0, "選ばれている欄は入力できない状態です。");
            }

            // Positions above 65535 cannot be read back across processes, so such fields use the paste route.
            if (!TryGetSelection(hwnd, out int start, out int end) || !TryGetLength(hwnd, out long before))
            {
                return new EditInsertResult(EditInsertStatus.NotApplicable);
            }

            string? stop = preflight?.Invoke();
            if (stop != null) return new EditInsertResult(EditInsertStatus.Refused, 0, stop);
            IntPtr sent = SendMessageTimeoutW(hwnd, EM_REPLACESEL, new IntPtr(1), text, SMTO_ABORTIFHUNG | SMTO_ERRORONEXIT, ReplaceTimeoutMs, out _);
            if (sent == IntPtr.Zero)
            {
                // A timed-out message may still be processed later: never retry another way.
                return new EditInsertResult(EditInsertStatus.Unknown, 0, "入力先の応答がなかったため、入力されたか確認できませんでした。入力欄を確認してください。");
            }

            // The target handled the message; selection/length verification below can still take time.
            onInputDispatched?.Invoke();
            if (!TryGetSelection(hwnd, out int newStart, out int newEnd) || !TryGetLength(hwnd, out long after))
            {
                return new EditInsertResult(EditInsertStatus.Unknown, 0, "入力されたか確認できませんでした。入力欄を確認してください。");
            }

            int n = text.Length;
            bool hadSelection = end != start;
            if (newStart == newEnd && newStart == start + n && (hadSelection || after - before == n))
            {
                return new EditInsertResult(EditInsertStatus.Inserted, n);
            }

            int got = newStart - start;
            if (newStart == newEnd && got > 0 && got < n && (hadSelection || after - before == got))
            {
                return new EditInsertResult(EditInsertStatus.Partial, got, "入力欄の文字数の上限などで、一部だけ入力しました。");
            }

            return new EditInsertResult(EditInsertStatus.Unknown, 0, "入力されたか確認できませんでした。入力欄を確認してください。");
        }

        private static bool TryGetSelection(IntPtr hwnd, out int start, out int end)
        {
            start = end = 0;
            if (SendMessageTimeoutW(hwnd, EM_GETSEL, IntPtr.Zero, IntPtr.Zero, SMTO_ABORTIFHUNG | SMTO_ERRORONEXIT, QueryTimeoutMs, out IntPtr result) == IntPtr.Zero)
            {
                return false;
            }

            long packed = result.ToInt64();
            start = (int)(packed & 0xFFFF);
            end = (int)((packed >> 16) & 0xFFFF);
            return start != 0xFFFF && end != 0xFFFF && start <= end;
        }

        private static bool TryGetLength(IntPtr hwnd, out long length)
        {
            length = 0;
            if (SendMessageTimeoutW(hwnd, WM_GETTEXTLENGTH, IntPtr.Zero, IntPtr.Zero, SMTO_ABORTIFHUNG | SMTO_ERRORONEXIT, QueryTimeoutMs, out IntPtr result) == IntPtr.Zero)
            {
                return false;
            }

            length = result.ToInt64();
            return length >= 0;
        }

        [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", SetLastError = true)]
        private static extern IntPtr SendMessageTimeoutW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result);

        [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr SendMessageTimeoutW(IntPtr hWnd, uint msg, IntPtr wParam, string lParam, uint flags, uint timeout, out IntPtr result);

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
        private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int index);

        [DllImport("user32.dll")]
        private static extern bool IsWindowEnabled(IntPtr hWnd);
    }
}
