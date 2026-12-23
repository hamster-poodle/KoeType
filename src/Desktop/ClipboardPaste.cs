using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace KoeType.Desktop
{
    internal enum PasteStatus
    {
        Pasted,
        NotPasted,
        Unknown,
    }

    internal enum ClipboardRestore
    {
        Untouched,
        Restored,
        KeptNewerCopy,
        Failed,
    }

    internal sealed class PasteOutcome
    {
        public PasteOutcome(PasteStatus status, string? reason, ClipboardRestore restore)
        {
            Status = status;
            Reason = reason;
            Restore = restore;
        }

        public PasteStatus Status { get; }

        public string? Reason { get; }

        public ClipboardRestore Restore { get; }
    }

    /// <summary>
    /// One paste of a finished string through a temporary clipboard entry that is excluded from clipboard
    /// history, cloud sync and clipboard monitors. The text is offered with delayed rendering, so the read by
    /// the target tells when the paste happened; afterwards the previous clipboard contents (copied in full
    /// beforehand, never referenced lazily) are put back unless someone copied something new meanwhile.
    /// </summary>
    internal static class ClipboardPaste
    {
        /// <param name="readerProcessIds">Processes whose clipboard read counts as the paste.</param>
        /// <param name="preflight">Runs right before the paste key; returns a reason to stop, or null.</param>
        /// <param name="sendPaste">Sends the paste key once; true when the key press reached the input queue.</param>
        /// <param name="readBack">Read-only check for a confirmed edit while the clipboard is still ours.</param>
        public static Task<PasteOutcome> RunAsync(string text, IntPtr targetWindow, uint[] readerProcessIds, Func<string?> preflight, Func<bool> sendPaste, Func<bool>? readBack)
        {
            TaskCompletionSource<PasteOutcome> completion = new TaskCompletionSource<PasteOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
            Thread thread = new Thread(() =>
            {
                try
                {
                    Session session = new Session(text, targetWindow, readerProcessIds, preflight, sendPaste, readBack);
                    completion.TrySetResult(session.Run());
                }
                catch (Exception ex) { completion.TrySetException(ex); }
            });
            // On a normal tray exit, finish restoring the user's clipboard before the process ends.
            thread.IsBackground = false;
            thread.Name = "KoeType paste";
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            return completion.Task;
        }

        private sealed class Session
        {
            private const int OpenTimeoutMs = 1500;
            private const int ReadTimeoutMs = 3000;
            private const int HungReadTimeoutMs = 8000;
            private const int TargetReadGraceMs = 150;
            private const int OtherReadGraceMs = 700;
            private const int RestoreTimeoutMs = 5000;

            private readonly string text;
            private readonly IntPtr targetWindow;
            private readonly uint[] readers;
            private readonly Func<string?> preflight;
            private readonly Func<bool> sendPaste;
            private readonly Func<bool>? readBack;

            private OwnerWindow? owner;
            private bool pasteSent;
            private bool rendered;
            private bool renderedByTarget;
            private long renderedAt;
            private bool replacedByOther;
            private bool emptyingSelf;

            public Session(string text, IntPtr targetWindow, uint[] readers, Func<string?> preflight, Func<bool> sendPaste, Func<bool>? readBack)
            {
                this.text = text;
                this.targetWindow = targetWindow;
                this.readers = readers;
                this.preflight = preflight;
                this.sendPaste = sendPaste;
                this.readBack = readBack;
            }

            public PasteOutcome Run()
            {
                ClipboardSnapshot? snapshot = null;
                bool modified = false;
                ClipboardRestore restore = ClipboardRestore.Untouched;
                try
                {
                    owner = new OwnerWindow(this);
                    owner.CreateHandle(new CreateParams { Parent = new IntPtr(-3) });

                    if (!OpenWithRetry(OpenTimeoutMs))
                    {
                        return new PasteOutcome(PasteStatus.NotPasted, "クリップボードを他のアプリが使用中のため、入力していません。", restore);
                    }

                    bool offered;
                    try
                    {
                        snapshot = ClipboardSnapshot.Capture(out string? unsupported);
                        if (snapshot == null)
                        {
                            return new PasteOutcome(PasteStatus.NotPasted, unsupported, restore);
                        }

                        emptyingSelf = true;
                        modified = Native.EmptyClipboard();
                        emptyingSelf = false;
                        if (!modified)
                        {
                            return new PasteOutcome(PasteStatus.NotPasted, "クリップボードを使えなかったため、入力していません。", restore);
                        }

                        // Delayed rendering: success returns NULL, so only the error code tells.
                        offered = Native.SetPrivacyFlags();
                        if (offered)
                        {
                            Native.SetClipboardData(Native.CF_UNICODETEXT, IntPtr.Zero);
                            offered = Marshal.GetLastPInvokeError() == 0;
                        }
                    }
                    finally
                    {
                        Native.CloseClipboard();
                    }

                    string? stop = offered ? null : "クリップボードを使えなかったため、入力していません。";
                    if (stop == null)
                    {
                        Pump(0);
                        // UI Automation can enqueue a browser edit. Keep servicing
                        // this clipboard owner until acquisition has finished.
                        if (replacedByOther) stop = "クリップボードが別の内容に変わったため、入力していません。";
                        else
                        {
                            var check = Task.Run(preflight);
                            Pump(Timeout.Infinite, check);
                            stop = check.GetAwaiter().GetResult();
                        }
                        if (stop == null && Native.GetClipboardOwner() != owner.Handle)
                            stop = "クリップボードが別の内容に変わったため、入力していません。";
                    }

                    if (stop != null)
                    {
                        restore = Restore(snapshot);
                        modified = false;
                        return new PasteOutcome(PasteStatus.NotPasted, stop, restore);
                    }

                    pasteSent = true;
                    if (!sendPaste())
                    {
                        restore = Restore(snapshot);
                        modified = false;
                        return new PasteOutcome(PasteStatus.NotPasted, "入力先がキー操作を受け付けませんでした。", restore);
                    }

                    bool verified = WaitForRead();
                    restore = Restore(snapshot);
                    modified = false;

                    // An editor can read and then reject a paste. Use readback whenever we have a range.
                    if (verified || (readBack == null && renderedByTarget))
                    {
                        return new PasteOutcome(PasteStatus.Pasted, null, restore);
                    }

                    string reason = replacedByOther
                        ? "貼り付けの前にクリップボードが別の内容に変わったため、入力されたか確認できませんでした。入力欄を確認してください。"
                        : "入力先が貼り付けを受け付けたか確認できませんでした。入力欄を確認してください。";
                    return new PasteOutcome(PasteStatus.Unknown, reason, restore);
                }
                catch (Exception ex)
                {
                    DesktopLog.Error("貼り付け入力", ex);
                    if (modified && snapshot != null)
                    {
                        restore = Restore(snapshot);
                        modified = false;
                    }

                    return pasteSent
                        ? new PasteOutcome(PasteStatus.Unknown, "入力されたか確認できませんでした。入力欄を確認してください。", restore)
                        : new PasteOutcome(PasteStatus.NotPasted, "入力の準備中にエラーが起きたため、入力していません。", restore);
                }
                finally
                {
                    if (modified && snapshot != null)
                    {
                        Restore(snapshot);
                    }

                    owner?.DestroyHandle();
                }
            }

            private bool WaitForRead()
            {
                long sentAt = Environment.TickCount64;
                while (!rendered && !replacedByOther)
                {
                    long waited = Environment.TickCount64 - sentAt;
                    if (waited >= HungReadTimeoutMs ||
                        (waited >= ReadTimeoutMs && !(targetWindow != IntPtr.Zero && Native.IsHungAppWindow(targetWindow))))
                    {
                        return false;
                    }

                    Pump(20, untilRendered: true);
                }

                if (rendered && !replacedByOther)
                {
                    // A browser may have an anonymous clipboard reader. Once
                    // the edit is visible we can release the clipboard at once.
                    int grace = renderedByTarget ? TargetReadGraceMs : OtherReadGraceMs;
                    long deadline = renderedAt + grace;
                    while (!replacedByOther && Environment.TickCount64 < deadline)
                    {
                        if (readBack == null) { Pump(grace); break; }
                        var check = Task.Run(readBack);
                        Pump((int)Math.Max(0, deadline - Environment.TickCount64), check);
                        if (replacedByOther) break;
                        if (!check.IsCompleted) break;
                        if (check.Result) return true;
                        Pump(20);
                    }
                }
                return false;
            }

            private ClipboardRestore Restore(ClipboardSnapshot snapshot)
            {
                // Opening only succeeds after the reader has closed the clipboard, which fences the paste read.
                if (!OpenWithRetry(RestoreTimeoutMs))
                {
                    DesktopLog.Info("クリップボードを元に戻せませんでした（使用中）。");
                    return ClipboardRestore.Failed;
                }

                try
                {
                    if (replacedByOther || owner == null || Native.GetClipboardOwner() != owner.Handle)
                    {
                        return ClipboardRestore.KeptNewerCopy;
                    }

                    emptyingSelf = true;
                    bool emptied = Native.EmptyClipboard();
                    emptyingSelf = false;
                    if (!emptied)
                    {
                        DesktopLog.Info("クリップボードを元に戻せませんでした（消去失敗）。");
                        return ClipboardRestore.Failed;
                    }

                    if (!snapshot.WriteAll())
                    {
                        DesktopLog.Info("クリップボードの一部の形式を元に戻せませんでした。");
                        return ClipboardRestore.Failed;
                    }

                    return ClipboardRestore.Restored;
                }
                finally
                {
                    Native.CloseClipboard();
                }
            }

            private bool OpenWithRetry(int timeoutMs)
            {
                long deadline = Environment.TickCount64 + timeoutMs;
                while (true)
                {
                    if (owner != null && Native.OpenClipboard(owner.Handle))
                    {
                        return true;
                    }

                    if (Environment.TickCount64 >= deadline)
                    {
                        return false;
                    }

                    Pump(15);
                }
            }

            internal void OnRenderFormat(uint format)
            {
                if (format != Native.CF_UNICODETEXT || replacedByOther || !pasteSent)
                {
                    return;
                }

                uint readerPid = 0;
                IntPtr opener = Native.GetOpenClipboardWindow();
                if (opener != IntPtr.Zero) Native.GetWindowThreadProcessId(opener, out readerPid);
                bool targetRead = readerPid != 0 && Array.IndexOf(readers, readerPid) >= 0;
                if (readerPid != 0 && !targetRead) return;
                // Some apps use OpenClipboard(NULL); their read can be served while the target is still
                // foreground, but unlike an identified target's read it does not confirm the paste.
                if (!targetRead && NativeMethods.GetForegroundWindow() != targetWindow) return;
                IntPtr data = Native.AllocText(text);
                if (data == IntPtr.Zero)
                {
                    return;
                }

                if (Native.SetClipboardData(Native.CF_UNICODETEXT, data) == IntPtr.Zero)
                {
                    Native.GlobalFree(data);
                    return;
                }

                if (!rendered)
                {
                    rendered = true;
                    renderedAt = Environment.TickCount64;
                    renderedByTarget = targetRead;
                }
            }

            internal void OnDestroyClipboard()
            {
                if (!emptyingSelf)
                {
                    replacedByOther = true;
                }
            }

            // Wake on the worker's completion as well as window messages. A reader
            // can synchronously request the text while the worker is querying UIA.
            private void Pump(int milliseconds, Task? worker = null, bool untilRendered = false)
            {
                long end = milliseconds == Timeout.Infinite ? long.MaxValue : Environment.TickCount64 + milliseconds;
                var signal = (worker as IAsyncResult)?.AsyncWaitHandle;
                IntPtr[]? handles = signal == null ? null : [signal.SafeWaitHandle.DangerousGetHandle()];
                while (true)
                {
                    while (Native.PeekMessage(out Native.MSG msg, IntPtr.Zero, 0, 0, Native.PM_REMOVE))
                    {
                        Native.TranslateMessage(ref msg);
                        Native.DispatchMessage(ref msg);
                    }

                    long left = end - Environment.TickCount64;
                    if (left <= 0 || worker?.IsCompleted == true || (untilRendered && (rendered || replacedByOther))) return;
                    if (worker != null && milliseconds != Timeout.Infinite && replacedByOther) return;
                    Native.MsgWaitForMultipleObjectsEx(handles == null ? 0u : 1u, handles, (uint)Math.Min(left, uint.MaxValue),
                        Native.QS_ALLINPUT, Native.MWMO_INPUTAVAILABLE);
                    GC.KeepAlive(signal);
                }
            }
        }

        private sealed class OwnerWindow : NativeWindow
        {
            private const int WM_RENDERFORMAT = 0x0305;
            private const int WM_RENDERALLFORMATS = 0x0306;
            private const int WM_DESTROYCLIPBOARD = 0x0307;

            private readonly Session session;

            public OwnerWindow(Session session)
            {
                this.session = session;
            }

            protected override void WndProc(ref Message m)
            {
                try
                {
                    switch (m.Msg)
                    {
                        case WM_RENDERFORMAT:
                            session.OnRenderFormat((uint)m.WParam.ToInt64());
                            m.Result = IntPtr.Zero;
                            return;
                        case WM_RENDERALLFORMATS:
                            // Only reached if restoring failed: the unread text is simply dropped.
                            m.Result = IntPtr.Zero;
                            return;
                        case WM_DESTROYCLIPBOARD:
                            session.OnDestroyClipboard();
                            m.Result = IntPtr.Zero;
                            return;
                    }
                }
                catch (Exception ex)
                {
                    DesktopLog.Error("貼り付け入力", ex);
                    return;
                }

                base.WndProc(ref m);
            }
        }

        /// <summary>A full, owned copy of every clipboard format, taken while the clipboard is open.</summary>
        internal sealed class ClipboardSnapshot
        {
            private const long MaxTotalBytes = 512L * 1024 * 1024;
            private const string Unsupported = "クリップボードに元へ戻せない形式のデータがあるため、入力していません。";

            private readonly List<(uint Format, byte[] Data, bool Emf)> items = new List<(uint, byte[], bool)>();
            private readonly HashSet<uint> present = new HashSet<uint>();

            public bool IsEmpty => items.Count == 0;

            /// <summary>Returns null (with a reason) when something could not be copied; the clipboard is left untouched.</summary>
            public static ClipboardSnapshot? Capture(out string? reason)
            {
                reason = null;
                ClipboardSnapshot snapshot = new ClipboardSnapshot();
                List<uint> formats = new List<uint>();
                uint format = 0;
                while ((format = Native.EnumClipboardFormats(format)) != 0)
                {
                    formats.Add(format);
                }

                if (Marshal.GetLastPInvokeError() != 0)
                {
                    reason = "クリップボードの内容を確認できなかったため、入力していません。";
                    return null;
                }

                long total = 0;
                List<uint> missing = new List<uint>();
                bool ole = false;
                uint emptyEnterpriseId = 0;
                foreach (uint f in formats)
                {
                    snapshot.present.Add(f);
                    if (f == Native.CF_BITMAP || f == Native.CF_PALETTE || f == Native.CF_METAFILEPICT)
                    {
                        // Windows derives these from CF_DIB / CF_ENHMETAFILE again after restoring.
                        missing.Add(f);
                        continue;
                    }

                    if (f == Native.CF_OWNERDISPLAY || (f >= 0x0080 && f <= 0x008F) || (f >= 0x0200 && f <= 0x03FF))
                    {
                        reason = Unsupported;
                        return null;
                    }

                    if (f >= 0xC000)
                    {
                        string name = Native.GetFormatName(f);
                        if (string.Equals(name, "FileContents", StringComparison.Ordinal))
                        {
                            // Virtual files from a live data object cannot be copied out in full.
                            reason = Unsupported;
                            return null;
                        }

                        if (string.Equals(name, "DataObject", StringComparison.Ordinal))
                        {
                            // Points at the previous owner's live OLE object, which is released on empty.
                            ole = true;
                            continue;
                        }
                    }

                    IntPtr handle = Native.GetClipboardData(f);
                    if (handle == IntPtr.Zero)
                    {
                        if (Marshal.GetLastPInvokeError() == 0 && f >= 0xC000 &&
                            Native.GetFormatName(f) == "EnterpriseDataProtectionId")
                            emptyEnterpriseId = f;
                        missing.Add(f);
                        continue;
                    }

                    long remaining = MaxTotalBytes - total;
                    bool tooLarge;
                    byte[]? data = f == Native.CF_ENHMETAFILE
                        ? Native.ReadEnhMetaFile(handle, remaining, out tooLarge)
                        : Native.ReadGlobal(handle, remaining, out tooLarge);
                    if (tooLarge)
                    {
                        reason = "クリップボードのデータが大きいため、入力していません。";
                        return null;
                    }
                    if (data == null)
                    {
                        missing.Add(f);
                        continue;
                    }

                    total += data.Length;
                    snapshot.items.Add((f, data, f == Native.CF_ENHMETAFILE));
                }

                foreach (uint f in missing)
                {
                    // Notepad advertises a delayed enterprise ID even for ordinary OLE text on an unmanaged PC.
                    if (f == emptyEnterpriseId && ole && snapshot.Has(Native.CF_UNICODETEXT) &&
                        !Windows.Security.EnterpriseData.ProtectionPolicyManager.IsProtectionEnabled) continue;
                    if (!snapshot.CoveredBySynthesis(f))
                    {
                        reason = Unsupported;
                        return null;
                    }
                }

                return snapshot;
            }

            private bool Has(uint format)
            {
                foreach (var item in items)
                {
                    if (item.Format == format)
                    {
                        return true;
                    }
                }

                return false;
            }

            private bool CoveredBySynthesis(uint format)
            {
                switch (format)
                {
                    case Native.CF_TEXT:
                    case Native.CF_OEMTEXT:
                    case Native.CF_UNICODETEXT:
                    case Native.CF_LOCALE:
                        return Has(Native.CF_UNICODETEXT) || Has(Native.CF_TEXT) || Has(Native.CF_OEMTEXT);
                    case Native.CF_BITMAP:
                    case Native.CF_DIB:
                    case Native.CF_DIBV5:
                    case Native.CF_PALETTE:
                        return Has(Native.CF_DIB) || Has(Native.CF_DIBV5);
                    case Native.CF_METAFILEPICT:
                    case Native.CF_ENHMETAFILE:
                        return Has(Native.CF_ENHMETAFILE);
                    default:
                        return false;
                }
            }

            /// <summary>Clipboard must be open and emptied by the caller.</summary>
            public bool WriteAll()
            {
                bool ok = true;
                foreach (var item in items)
                {
                    IntPtr handle = item.Emf ? Native.SetEnhMetaFileBits((uint)item.Data.Length, item.Data) : Native.AllocBytes(item.Data);
                    if (handle == IntPtr.Zero)
                    {
                        ok = false;
                        continue;
                    }

                    if (Native.SetClipboardData(item.Format, handle) == IntPtr.Zero)
                    {
                        if (item.Emf)
                        {
                            Native.DeleteEnhMetaFile(handle);
                        }
                        else
                        {
                            Native.GlobalFree(handle);
                        }

                        ok = false;
                    }
                }

                // The restored copy is not new content: keep it out of history, cloud sync and monitors
                // unless the original carried its own settings.
                if (!IsEmpty)
                {
                    Native.SetPrivacyFlags(present);
                }

                return ok;
            }
        }

        private static class Native
        {
            public const uint CF_TEXT = 1;
            public const uint CF_BITMAP = 2;
            public const uint CF_METAFILEPICT = 3;
            public const uint CF_OEMTEXT = 7;
            public const uint CF_DIB = 8;
            public const uint CF_PALETTE = 9;
            public const uint CF_UNICODETEXT = 13;
            public const uint CF_ENHMETAFILE = 14;
            public const uint CF_LOCALE = 16;
            public const uint CF_DIBV5 = 17;
            public const uint CF_OWNERDISPLAY = 0x0080;

            public const uint PM_REMOVE = 0x0001;
            public const uint QS_ALLINPUT = 0x04FF;
            public const uint MWMO_INPUTAVAILABLE = 0x0004;

            private const uint GMEM_MOVEABLE = 0x0002;

            private static readonly uint ExcludeFormat = RegisterClipboardFormat("ExcludeClipboardContentFromMonitorProcessing");
            private static readonly uint HistoryFormat = RegisterClipboardFormat("CanIncludeInClipboardHistory");
            private static readonly uint CloudFormat = RegisterClipboardFormat("CanUploadToCloudClipboard");

            [StructLayout(LayoutKind.Sequential)]
            public struct MSG
            {
                public IntPtr hwnd;
                public uint message;
                public IntPtr wParam;
                public IntPtr lParam;
                public uint time;
                public int ptX;
                public int ptY;
                public uint lPrivate;
            }

            public static bool SetPrivacyFlags(HashSet<uint>? skip = null)
            {
                return Protected(ExcludeFormat) && Protected(HistoryFormat) && Protected(CloudFormat);

                bool Protected(uint format) => format != 0 && (skip?.Contains(format) == true || SetDword(format, 0));
            }

            private static bool SetDword(uint format, int value)
            {
                IntPtr handle = AllocBytes(BitConverter.GetBytes(value));
                if (handle == IntPtr.Zero) return false;
                if (SetClipboardData(format, handle) != IntPtr.Zero) return true;
                GlobalFree(handle);
                return false;
            }

            public static string GetFormatName(uint format)
            {
                StringBuilder builder = new StringBuilder(256);
                int length = GetClipboardFormatName(format, builder, builder.Capacity);
                return length > 0 ? builder.ToString() : string.Empty;
            }

            public static byte[]? ReadGlobal(IntPtr handle, long remaining, out bool tooLarge)
            {
                UIntPtr size = GlobalSize(handle);
                tooLarge = size.ToUInt64() > (ulong)remaining;
                if (tooLarge) return null;
                if (size == UIntPtr.Zero)
                {
                    return Marshal.GetLastPInvokeError() == 0 ? Array.Empty<byte>() : null;
                }

                ulong length = size.ToUInt64();
                IntPtr pointer = GlobalLock(handle);
                if (pointer == IntPtr.Zero)
                {
                    return null;
                }

                try
                {
                    byte[] data = new byte[(int)length];
                    Marshal.Copy(pointer, data, 0, data.Length);
                    return data;
                }
                finally
                {
                    GlobalUnlock(handle);
                }
            }

            public static byte[]? ReadEnhMetaFile(IntPtr handle, long remaining, out bool tooLarge)
            {
                uint size = GetEnhMetaFileBits(handle, 0, null);
                tooLarge = size > remaining;
                if (size == 0 || tooLarge)
                {
                    return null;
                }

                byte[] data = new byte[size];
                return GetEnhMetaFileBits(handle, size, data) == size ? data : null;
            }

            public static IntPtr AllocBytes(byte[] data)
            {
                IntPtr handle = GlobalAlloc(GMEM_MOVEABLE, new UIntPtr((uint)data.Length));
                if (handle == IntPtr.Zero || data.Length == 0)
                {
                    return handle;
                }

                IntPtr pointer = GlobalLock(handle);
                if (pointer == IntPtr.Zero)
                {
                    GlobalFree(handle);
                    return IntPtr.Zero;
                }

                Marshal.Copy(data, 0, pointer, data.Length);
                GlobalUnlock(handle);
                return handle;
            }

            public static IntPtr AllocText(string value)
            {
                byte[] data = new byte[(value.Length + 1) * 2];
                Encoding.Unicode.GetBytes(value, 0, value.Length, data, 0);
                return AllocBytes(data);
            }

            [DllImport("user32.dll", SetLastError = true)]
            public static extern bool OpenClipboard(IntPtr owner);

            [DllImport("user32.dll", SetLastError = true)]
            public static extern bool CloseClipboard();

            [DllImport("user32.dll", SetLastError = true)]
            public static extern bool EmptyClipboard();

            [DllImport("user32.dll", SetLastError = true)]
            public static extern uint EnumClipboardFormats(uint format);

            [DllImport("user32.dll", SetLastError = true)]
            public static extern IntPtr GetClipboardData(uint format);

            [DllImport("user32.dll", SetLastError = true)]
            public static extern IntPtr SetClipboardData(uint format, IntPtr data);

            [DllImport("user32.dll")]
            public static extern IntPtr GetClipboardOwner();

            [DllImport("user32.dll")]
            public static extern IntPtr GetOpenClipboardWindow();

            [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "RegisterClipboardFormatW")]
            private static extern uint RegisterClipboardFormat(string name);

            [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetClipboardFormatNameW")]
            private static extern int GetClipboardFormatName(uint format, StringBuilder name, int maxCount);

            [DllImport("user32.dll")]
            public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

            [DllImport("user32.dll")]
            public static extern bool IsHungAppWindow(IntPtr hWnd);

            [DllImport("user32.dll", EntryPoint = "PeekMessageW")]
            public static extern bool PeekMessage(out MSG msg, IntPtr hWnd, uint filterMin, uint filterMax, uint remove);

            [DllImport("user32.dll")]
            public static extern bool TranslateMessage(ref MSG msg);

            [DllImport("user32.dll", EntryPoint = "DispatchMessageW")]
            public static extern IntPtr DispatchMessage(ref MSG msg);

            [DllImport("user32.dll")]
            public static extern uint MsgWaitForMultipleObjectsEx(uint count, IntPtr[]? handles, uint milliseconds, uint wakeMask, uint flags);

            [DllImport("kernel32.dll", SetLastError = true)]
            private static extern IntPtr GlobalAlloc(uint flags, UIntPtr bytes);

            [DllImport("kernel32.dll", SetLastError = true)]
            public static extern IntPtr GlobalFree(IntPtr handle);

            [DllImport("kernel32.dll", SetLastError = true)]
            private static extern IntPtr GlobalLock(IntPtr handle);

            [DllImport("kernel32.dll", SetLastError = true)]
            private static extern bool GlobalUnlock(IntPtr handle);

            [DllImport("kernel32.dll", SetLastError = true)]
            private static extern UIntPtr GlobalSize(IntPtr handle);

            [DllImport("gdi32.dll")]
            private static extern uint GetEnhMetaFileBits(IntPtr handle, uint size, byte[]? data);

            [DllImport("gdi32.dll")]
            public static extern IntPtr SetEnhMetaFileBits(uint size, byte[] data);

            [DllImport("gdi32.dll")]
            public static extern bool DeleteEnhMetaFile(IntPtr handle);
        }
    }
}
