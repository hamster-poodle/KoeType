using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using static KoeType.Desktop.NativeMethods;

namespace KoeType.Desktop
{
    internal sealed class InsertOutcome
    {
        private InsertOutcome(ResultStatus status, int sent, int total, string? reason)
        {
            Status = status;
            SentChars = sent;
            TotalChars = total;
            Reason = reason;
        }

        public int SentChars { get; }

        public int TotalChars { get; }

        public string? Reason { get; }

        public ResultStatus Status { get; }

        public bool Partly => Status == ResultStatus.PartlyInserted;

        public bool OfferCopy { get; private init; }

        public static InsertOutcome Blocked(string reason) =>
            new InsertOutcome(ResultStatus.NotInserted, 0, 0, reason) { OfferCopy = true };

        public static InsertOutcome Success(int total, string? note = null) => new InsertOutcome(ResultStatus.Inserted, total, total, note);

        public static InsertOutcome Failed(string reason, int sent = 0, int total = 0) =>
            new InsertOutcome(sent > 0 ? ResultStatus.PartlyInserted : ResultStatus.NotInserted, sent, total, reason);

        public static InsertOutcome Unconfirmed(string reason, int total) => new InsertOutcome(ResultStatus.Unconfirmed, 0, total, reason);
    }

    internal sealed record Replacement(DictationRange Range, string Expected, Func<bool> IsCurrent);

    /// <summary>One guarded edit or paste. A correction must still own the entire dictated range.</summary>
    internal static class TextInsertion
    {
        internal const int PasteMarker = 0x4B6F6554;
        private const ushort VK_V = 0x56;
        private const uint MAPVK_VK_TO_VSC = 0;
        private static readonly int InputSize = Marshal.SizeOf<INPUT>();
        private static int busy;

        /// <summary>Line breaks and tabs would act as Enter/Tab in the target, so they become spaces.</summary>
        public static string Normalize(string? text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return string.Empty;
            }

            StringBuilder builder = new StringBuilder(text.Length);
            bool lastWasSpace = false;
            foreach (char c in text)
            {
                bool breakLike = c == '\r' || c == '\n' || c == '\t' || c == '\u2028' || c == '\u2029' || c == '\u0085';
                if (breakLike || c == ' ')
                {
                    if (!lastWasSpace && builder.Length > 0)
                    {
                        builder.Append(' ');
                    }

                    lastWasSpace = true;
                    continue;
                }

                if (char.IsControl(c))
                {
                    continue;
                }

                builder.Append(c);
                lastWasSpace = false;
            }

            return builder.ToString().Trim();
        }

        public static async Task<InsertOutcome> RunAsync(
            string text,
            TargetSnapshot start,
            Task<FocusedElementInfo?> startFocusTask,
            int hotkeyVirtualKey,
            CancellationToken cancellation,
            Action? onInputDispatched = null,
            Action<DictationRange?>? captureRange = null,
            Replacement? replacement = null)
        {
            if (start.IsEmpty)
            {
                return InsertOutcome.Failed("開始したときの入力先を確認できませんでした。");
            }

            if (start.IsOwnProcess)
            {
                return InsertOutcome.Failed("KoeType の画面が選ばれていたため、入力していません。");
            }

            if (string.IsNullOrEmpty(text))
            {
                return InsertOutcome.Failed("入力する文字がありません。");
            }

            // Ctrl/Alt still held would turn the insertion into shortcuts in the target app.
            long waitStarted = Environment.TickCount64;
            while (AnyKeyHeld(hotkeyVirtualKey))
            {
                if (cancellation.IsCancellationRequested)
                {
                    return InsertOutcome.Failed("取り消したため、入力していません。");
                }

                if (Environment.TickCount64 - waitStarted > 8000)
                {
                    return InsertOutcome.Failed("キーが押されたままだったため、入力していません。");
                }

                try
                {
                    await Task.Delay(30, cancellation).ConfigureAwait(true);
                }
                catch (OperationCanceledException)
                {
                    return InsertOutcome.Failed("取り消したため、入力していません。");
                }
            }

            FocusedElementInfo? startFocus;
            try { startFocus = await startFocusTask.WaitAsync(TimeSpan.FromMilliseconds(800), cancellation); }
            catch (TimeoutException) { startFocus = null; }
            catch (OperationCanceledException) { return InsertOutcome.Failed("取り消したため、入力していません。"); }
            FocusedElementInfo? nowFocus = await RecheckAsync(startFocus, cancellation);
            if (cancellation.IsCancellationRequested)
            {
                return InsertOutcome.Failed("取り消したため、入力していません。");
            }

            InsertOutcome? problem = TargetGuard.Check(start, startFocus, TargetSnapshot.Capture(), nowFocus);
            if (problem != null) return problem;

            // A second insertion would take this one's temporary clipboard entry for the user's own data.
            if (Interlocked.Exchange(ref busy, 1) == 1)
            {
                return InsertOutcome.Failed("前の入力を処理中のため、入力していません。");
            }

            try
            {
                DictationRange? range = replacement?.Range;
                if (captureRange != null)
                {
                    // Range support is optional. A slow accessibility provider must
                    // not prevent a normal, guarded first insertion.
                    try
                    {
                        range = await Task.Run(() => DictationRange.Capture(start, startFocus))
                            .WaitAsync(TimeSpan.FromMilliseconds(600), cancellation);
                    }
                    catch (TimeoutException) { }
                    catch (OperationCanceledException) { return InsertOutcome.Failed("取り消したため、入力していません。"); }
                    captureRange(range);
                }
                return await InsertAsync(text, start, startFocus, hotkeyVirtualKey, cancellation,
                    onInputDispatched, replacement, range).ConfigureAwait(true);
            }
            finally
            {
                Volatile.Write(ref busy, 0);
            }
        }

        // Retry only the lookup, and only with an established identity. A different field is conclusive.
        private static async Task<FocusedElementInfo?> RecheckAsync(FocusedElementInfo? original, CancellationToken cancellation)
        {
            var timeout = TimeSpan.FromMilliseconds(700);
            var current = await FocusedElementInfo.QueryAsync(timeout).ConfigureAwait(false);
            if (original?.RuntimeId is not { Length: > 0 } || current?.RuntimeId is { Length: > 0 } ||
                current is { IsPassword: true } or { IsEnabled: false } or { ValueReadOnly: true } ||
                cancellation.IsCancellationRequested) return current;
            return await FocusedElementInfo.QueryAsync(timeout).ConfigureAwait(false);
        }

        private static async Task<InsertOutcome> InsertAsync(string text, TargetSnapshot start, FocusedElementInfo? startFocus,
            int hotkeyVirtualKey, CancellationToken cancellation, Action? onInputDispatched, Replacement? replacement, DictationRange? range)
        {
            const string changed = "入力欄の選択が変わったため、入力していません。";
            InsertOutcome? refusal = null;
            string? Check()
            {
                if (replacement?.IsCurrent() == false) return changed;
                refusal = StillSameTarget(start, hotkeyVirtualKey, cancellation);
                return refusal?.Reason;
            }
            bool Select() => replacement == null || replacement.Range.Select(replacement.Expected, text.Length, () => Check() == null);
            string? CheckSelection() => replacement != null && !replacement.Range.IsSelected(replacement.Expected) ? changed : Check();
            void Restore() => replacement?.Range.RestoreCaret(replacement.Expected);
            string? problem = Check();
            if (problem != null)
            {
                return refusal ?? InsertOutcome.Failed(problem);
            }

            IntPtr field = start.FocusWindow;
            if (EditControlInsertion.IsStandardEdit(field))
            {
                EditInsertResult edit = await Task.Run(() =>
                {
                    if (!Select()) return new EditInsertResult(EditInsertStatus.Refused, reason: changed);
                    var result = EditControlInsertion.TryReplaceSelection(field, text, CheckSelection,
                        () => NotifyDispatched(onInputDispatched));
                    if (result.Status is EditInsertStatus.Refused or EditInsertStatus.NotApplicable) Restore();
                    return result;
                }).ConfigureAwait(true);
                switch (edit.Status)
                {
                    case EditInsertStatus.Inserted:
                        return InsertOutcome.Success(text.Length);
                    case EditInsertStatus.Partial:
                        return InsertOutcome.Failed(edit.Reason ?? string.Empty, edit.Inserted, text.Length);
                    case EditInsertStatus.Refused:
                        return refusal ?? InsertOutcome.Failed(edit.Reason ?? string.Empty, 0, text.Length);
                    case EditInsertStatus.Unknown:
                        return InsertOutcome.Unconfirmed(edit.Reason ?? "入力先を確認してください。", text.Length);
                }

                if (replacement != null) return InsertOutcome.Failed(changed);
                // NotApplicable: nothing was changed, so the paste route below is safe.
            }

            uint fieldPid = 0;
            if (startFocus?.RuntimeId is not { Length: > 0 })
                return InsertOutcome.Blocked(TargetGuard.UnverifiedField);
            if (field != IntPtr.Zero)
            {
                GetWindowThreadProcessId(field, out fieldPid);
            }

            uint[] readers = fieldPid != 0 && fieldPid != start.ProcessId ? new[] { start.ProcessId, fieldPid } : new[] { start.ProcessId };
            PasteOutcome paste = await ClipboardPaste.RunAsync(
                text,
                start.Foreground,
                readers,
                () =>
                {
                    // Multiple browser fields share one HWND. Recheck the focused UIA element after
                    // clipboard preparation, as close as possible to the single paste gesture.
                    string? stop = Check();
                    if (stop != null) return stop;
                    var nowFocus = RecheckAsync(startFocus, cancellation).GetAwaiter().GetResult();
                    refusal = TargetGuard.Check(start, startFocus, TargetSnapshot.Capture(), nowFocus);
                    if (refusal != null) return refusal.Reason;
                    if (nowFocus?.RuntimeId is not { Length: > 0 })
                        return (refusal = InsertOutcome.Blocked(TargetGuard.UnverifiedField)).Reason;
                    if (!Select()) return changed;
                    return Check();
                },
                () =>
                {
                    bool sent = CheckSelection() == null && SendPasteKey();
                    if (sent) NotifyDispatched(onInputDispatched);
                    return sent;
                }, range == null ? null : () => range.Matches(text)).ConfigureAwait(true);

            string? note = paste.Reason;
            if (paste.Restore == ClipboardRestore.Failed)
                note = (note ?? string.Empty) + "元のクリップボードを完全には戻せませんでした。";
            switch (paste.Status)
            {
                case PasteStatus.Pasted:
                    return InsertOutcome.Success(text.Length, note);
                case PasteStatus.Unknown:
                    return InsertOutcome.Unconfirmed(note ?? "入力先を確認してください。", text.Length);
                default:
                    if (replacement != null) await Task.Run(Restore);
                    if (refusal?.OfferCopy == true && note != null) return InsertOutcome.Blocked(note);
                    return InsertOutcome.Failed(note ?? "入力していません。");
            }
        }

        /// <summary>Thread-agnostic Win32 re-check right before anything reaches the target.</summary>
        private static InsertOutcome? StillSameTarget(TargetSnapshot start, int hotkeyVirtualKey, CancellationToken cancellation)
        {
            if (cancellation.IsCancellationRequested)
            {
                return InsertOutcome.Failed("取り消したため、入力していません。");
            }

            TargetSnapshot now = TargetSnapshot.Capture();
            if (now.Foreground != start.Foreground || now.ProcessId != start.ProcessId || now.InMenu ||
                (start.FocusWindow != IntPtr.Zero && now.FocusWindow != start.FocusWindow))
            {
                return InsertOutcome.Blocked("入力先が変わったため、入力していません。");
            }

            if (AnyKeyHeld(hotkeyVirtualKey))
            {
                return InsertOutcome.Failed("キーが押されたため、入力していません。");
            }

            return null;
        }

        /// <summary>Progress display only: runs on the worker thread and can never change the insertion.</summary>
        private static void NotifyDispatched(Action? onInputDispatched)
        {
            try
            {
                onInputDispatched?.Invoke();
            }
            catch (Exception ex)
            {
                DesktopLog.Error("入力の送出通知", ex);
            }
        }

        /// <summary>One Ctrl+V. Any key left down by a partial injection is released again.</summary>
        private static bool SendPasteKey()
        {
            ushort ctrlScan = (ushort)MapVirtualKey(VK_CONTROL, MAPVK_VK_TO_VSC);
            ushort vScan = (ushort)MapVirtualKey(VK_V, MAPVK_VK_TO_VSC);
            INPUT[] inputs =
            {
                Key(VK_CONTROL, ctrlScan, false),
                Key(VK_V, vScan, false),
                Key(VK_V, vScan, true),
                Key(VK_CONTROL, ctrlScan, true),
            };

            uint accepted = SendInput((uint)inputs.Length, inputs, InputSize);
            if (accepted < inputs.Length)
            {
                if (accepted == 2)
                {
                    SendInput(1, new[] { inputs[2] }, InputSize);
                }

                if (accepted >= 1)
                {
                    SendInput(1, new[] { inputs[3] }, InputSize);
                }
            }

            return accepted >= 2;
        }

        private static bool AnyKeyHeld(int hotkeyVirtualKey)
        {
            return IsKeyDown(VK_CONTROL)
                || IsKeyDown(VK_MENU)
                || IsKeyDown(VK_SHIFT)
                || IsKeyDown(VK_LWIN)
                || IsKeyDown(VK_RWIN)
                || (hotkeyVirtualKey != 0 && IsKeyDown(hotkeyVirtualKey));
        }

        private static INPUT Key(int vk, ushort scan, bool up)
        {
            return new INPUT
            {
                type = INPUT_KEYBOARD,
                U = new InputUnion
                {
                    ki = new KEYBDINPUT
                    {
                        wVk = (ushort)vk,
                        wScan = scan,
                        dwExtraInfo = PasteMarker,
                        dwFlags = up ? KEYEVENTF_KEYUP : 0,
                    },
                },
            };
        }

        [DllImport("user32.dll", EntryPoint = "MapVirtualKeyW")]
        private static extern uint MapVirtualKey(uint code, uint mapType);

    }
}
