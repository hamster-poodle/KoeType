using System;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Automation;

namespace KoeType.Desktop
{
    /// <summary>Where the user was typing when dictation started (Win32 view).</summary>
    internal sealed class TargetSnapshot
    {
        private TargetSnapshot()
        {
            ClassName = string.Empty;
        }

        public IntPtr Foreground { get; private set; }

        public uint ProcessId { get; private set; }

        public uint ThreadId { get; private set; }

        public IntPtr FocusWindow { get; private set; }

        public IntPtr CaretWindow { get; private set; }

        public bool InMenu { get; private set; }

        /// <summary>Caret rectangle in <see cref="CaretWindow"/> client coordinates (position only, no text).</summary>
        public NativeMethods.RECT CaretClientRect { get; private set; }

        public bool CaretVisible { get; private set; }

        public string ClassName { get; private set; }

        public bool IsEmpty => Foreground == IntPtr.Zero;

        public bool IsOwnProcess => ProcessId == (uint)Environment.ProcessId;

        public bool CanReturnTo() =>
            !IsEmpty && !IsOwnProcess && !InMenu && FocusWindow != IntPtr.Zero &&
            NativeMethods.GetWindowThreadProcessId(Foreground, out var pid) == ThreadId && pid == ProcessId &&
            NativeMethods.GetWindowClassName(Foreground) == ClassName &&
            (Foreground == FocusWindow || NativeMethods.IsChild(Foreground, FocusWindow)) &&
            NativeMethods.IsWindowEnabled(Foreground) && NativeMethods.IsWindowVisible(Foreground) &&
            NativeMethods.IsWindowEnabled(FocusWindow) && NativeMethods.IsWindowVisible(FocusWindow) &&
            !NativeMethods.IsIconic(Foreground);

        public static TargetSnapshot Capture()
        {
            TargetSnapshot snapshot = new TargetSnapshot();
            IntPtr foreground = NativeMethods.GetForegroundWindow();
            if (foreground == IntPtr.Zero)
            {
                return snapshot;
            }

            snapshot.Foreground = foreground;
            snapshot.ThreadId = NativeMethods.GetWindowThreadProcessId(foreground, out uint processId);
            snapshot.ProcessId = processId;
            snapshot.ClassName = NativeMethods.GetWindowClassName(foreground);

            NativeMethods.GUITHREADINFO info = new NativeMethods.GUITHREADINFO();
            info.cbSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.GUITHREADINFO>();
            if (snapshot.ThreadId != 0 && NativeMethods.GetGUIThreadInfo(snapshot.ThreadId, ref info))
            {
                snapshot.FocusWindow = info.hwndFocus;
                snapshot.CaretWindow = info.hwndCaret;
                snapshot.InMenu = (info.flags & (NativeMethods.GUI_INMENUMODE | NativeMethods.GUI_POPUPMENUMODE)) != 0;
                snapshot.CaretClientRect = info.rcCaret;
                snapshot.CaretVisible = (info.flags & NativeMethods.GUI_CARETBLINKING) != 0;
            }

            return snapshot;
        }
    }

    /// <summary>The focused element as seen through UI Automation (when the app exposes it).</summary>
    internal sealed class FocusedElementInfo
    {
        internal static readonly TimeSpan OpeningTimeout = TimeSpan.FromMilliseconds(1600);

        public int[]? RuntimeId { get; set; }

        public int ControlTypeId { get; set; }

        public bool IsPassword { get; set; }

        public bool IsEnabled { get; set; }

        public bool? ValueReadOnly { get; set; }

        public bool HasTextPattern { get; set; }

        public bool HasKeyboardFocus { get; private set; }

        public uint QueriedAt { get; } = unchecked((uint)Environment.TickCount);

        public uint OpenCodePromptProcess { get; private set; }

        public static async Task<FocusedElementInfo?> QueryAsync(TimeSpan timeout, Action<AutomationElement?, FocusedElementInfo?>? afterQuery = null)
        {
            var query = BeginQuery(afterQuery);
            try { return await query.WaitAsync(timeout).ConfigureAwait(false); }
            catch (TimeoutException) { return null; }
        }

        /// <summary>
        /// <paramref name="afterQuery"/> runs on the query thread only after the guard result is published,
        /// so a slow follow-up (indicator placement) never delays or loses the guard information.
        /// </summary>
        public static Task<FocusedElementInfo?> BeginQuery(Action<AutomationElement?, FocusedElementInfo?>? afterQuery,
            Task<(IntPtr Host, uint Time)>? chromiumReady = null)
        {
            if (afterQuery == null && chromiumReady == null) return Task.Run(() => Query(out _));
            var published = new TaskCompletionSource<FocusedElementInfo?>(TaskCreationOptions.RunContinuationsAsynchronously);
            _ = Task.Run(async () =>
            {
                var info = Query(out var element);
                uint queriedAt = unchecked((uint)Environment.TickCount);
                // The placeholder may disappear during FocusedElement itself.
                // A missing result alone never authorizes a second lookup.
                if (chromiumReady != null && (info == null || info is { IsPassword: false, IsEnabled: true,
                    HasKeyboardFocus: true, ValueReadOnly: true } && info.ControlTypeId == ControlType.Document.Id))
                {
                    try
                    {
                        var (host, time) = await chromiumReady.WaitAsync(OpeningTimeout).ConfigureAwait(false);
                        // Without a starting element, a later document could be a navigation.
                        if ((info != null || unchecked((int)(time - queriedAt)) <= 0) &&
                            (element == null || Unavailable(element)) && TargetSnapshot.Capture().FocusWindow == host)
                        {
                            var edit = Query(out var next);
                            NativeMethods.GetWindowThreadProcessId(host, out uint pid);
                            if (edit is { HasKeyboardFocus: true, ValueReadOnly: false, IsPassword: false, IsEnabled: true } &&
                                edit.ControlTypeId == ControlType.Edit.Id && pid != 0 && next?.Current.ProcessId == pid)
                            {
                                info = edit;
                                element = next;
                            }
                        }
                    }
                    catch (Exception) { info = null; }
                }
                published.TrySetResult(info);
                try { afterQuery?.Invoke(element, info); }
                catch (Exception) { }
            });
            return published.Task;
        }

        private static bool Unavailable(AutomationElement document)
        {
            try { _ = document.Current.HasKeyboardFocus; return false; }
            catch (ElementNotAvailableException) { return true; }
        }

        // Fetch a fresh snapshot for each guard, with one cross-process request per field.
        private static readonly CacheRequest Properties = FieldProperties();

        private static CacheRequest FieldProperties()
        {
            var fields = new CacheRequest { TreeFilter = Automation.RawViewCondition };
            fields.Add(AutomationElement.ControlTypeProperty);
            fields.Add(AutomationElement.AutomationIdProperty);
            fields.Add(AutomationElement.IsPasswordProperty);
            fields.Add(AutomationElement.IsEnabledProperty);
            fields.Add(AutomationElement.HasKeyboardFocusProperty);
            fields.Add(AutomationElement.IsTextPatternAvailableProperty);
            fields.Add(AutomationElement.IsValuePatternAvailableProperty);
            fields.Add(ValuePattern.IsReadOnlyProperty);
            return fields;
        }

        internal static FocusedElementInfo? Query(out AutomationElement? focused)
        {
            focused = null;
            try
            {
                using (Properties.Activate()) focused = AutomationElement.FocusedElement;
                if (focused == null) return null;

                var field = focused.Cached;
                bool? readOnly = focused.GetCachedPropertyValue(ValuePattern.IsReadOnlyProperty, true) as bool?;
                if (!field.IsPassword && field.IsEnabled && readOnly == null &&
                    (bool)focused.GetCachedPropertyValue(AutomationElement.IsValuePatternAvailableProperty))
                {
                    // Never substitute another focused element for an incomplete opening snapshot.
                    readOnly = focused.GetCurrentPropertyValue(ValuePattern.IsReadOnlyProperty, true) as bool?;
                    if (readOnly == null) return null;
                }
                return new FocusedElementInfo
                {
                    RuntimeId = focused.GetRuntimeId(),
                    ControlTypeId = field.ControlType?.Id ?? 0,
                    OpenCodePromptProcess = field.AutomationId == "prompt" && field.ControlType == ControlType.Edit &&
                        field.HasKeyboardFocus && field.IsEnabled && !field.IsPassword && readOnly == false
                        ? OpenCodeProcess(focused) : 0,
                    IsPassword = field.IsPassword,
                    IsEnabled = field.IsEnabled,
                    HasKeyboardFocus = field.HasKeyboardFocus,
                    ValueReadOnly = readOnly,
                    HasTextPattern = (bool)focused.GetCachedPropertyValue(AutomationElement.IsTextPatternAvailableProperty)
                };
            }
            catch (Exception)
            {
                // ElementNotAvailable, COM errors, providers that refuse: treat as unknown.
                return null;
            }
        }

        private static uint OpenCodeProcess(AutomationElement field)
        {
            // A web page can also name a field "prompt" and move focus after its first character.
            using var process = Process.GetProcessById(field.Current.ProcessId);
            return process.ProcessName.Equals("opencode-desktop", StringComparison.OrdinalIgnoreCase) ? (uint)process.Id : 0;
        }

        public bool SameElementAs(FocusedElementInfo other)
        {
            return RuntimeId is { Length: > 0 } && other.RuntimeId != null && RuntimeId.SequenceEqual(other.RuntimeId);
        }

        public bool SameElementAsCurrent() => Query(out _) is { HasKeyboardFocus: true } current && SameElementAs(current);

        public bool DifferentElementFrom(FocusedElementInfo other) =>
            RuntimeId is { Length: > 0 } && other.RuntimeId is { Length: > 0 } && !SameElementAs(other);
    }

    internal static class TargetGuard
    {
        private static readonly int[] NonTextControlTypes =
        {
            ControlType.Button.Id,
            ControlType.CheckBox.Id,
            ControlType.RadioButton.Id,
            ControlType.Hyperlink.Id,
            ControlType.Menu.Id,
            ControlType.MenuBar.Id,
            ControlType.MenuItem.Id,
            ControlType.List.Id,
            ControlType.ListItem.Id,
            ControlType.Tree.Id,
            ControlType.TreeItem.Id,
            ControlType.Tab.Id,
            ControlType.TabItem.Id,
            ControlType.ScrollBar.Id,
            ControlType.Slider.Id,
            ControlType.Image.Id,
            ControlType.TitleBar.Id,
            ControlType.ToolBar.Id,
            ControlType.SplitButton.Id,
            ControlType.ProgressBar.Id,
            ControlType.StatusBar.Id,
            ControlType.Header.Id,
            ControlType.HeaderItem.Id,
            ControlType.Thumb.Id,
        };

        private static readonly string[] ShellClasses = { "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd" };

        private static int? ownIntegrity;
        internal const string UnverifiedField = "入力欄を再確認できなかったため、入力していません。";

        /// <summary>Only a verified target can receive text. A blocked process can still offer manual copy.</summary>
        public static InsertOutcome? Check(TargetSnapshot start, FocusedElementInfo? startFocus, TargetSnapshot now, FocusedElementInfo? nowFocus)
        {
            if (start.IsEmpty)
            {
                return InsertOutcome.Failed("開始したときの入力先を確認できませんでした。");
            }

            if (start.IsOwnProcess)
            {
                return InsertOutcome.Failed("KoeType の画面が選ばれていたため、入力していません。");
            }

            if (!NativeMethods.IsWindow(start.Foreground))
            {
                return InsertOutcome.Failed("入力先のウィンドウが閉じられました。");
            }

            if (startFocus?.IsPassword == true || nowFocus?.IsPassword == true)
            {
                return InsertOutcome.Failed("パスワード欄には入力しません。");
            }

            if (now.Foreground != start.Foreground || now.ProcessId != start.ProcessId || now.ThreadId != start.ThreadId)
            {
                return InsertOutcome.Blocked("話し始めたときと別のウィンドウが前面にあるため、入力していません。");
            }

            if (NativeMethods.IsIconic(start.Foreground) || !NativeMethods.IsWindowVisible(start.Foreground))
            {
                return InsertOutcome.Failed("入力先のウィンドウが最小化されています。");
            }

            if (now.InMenu)
            {
                return InsertOutcome.Failed("メニューが開いているため、入力していません。");
            }

            if (start.FocusWindow != IntPtr.Zero && now.FocusWindow != start.FocusWindow)
            {
                return InsertOutcome.Blocked("入力欄の選択が変わったため、入力していません。");
            }

            if (startFocus != null && nowFocus != null && startFocus.DifferentElementFrom(nowFocus))
            {
                return InsertOutcome.Blocked("入力欄の選択が変わったため、入力していません。");
            }

            foreach (string shellClass in ShellClasses)
            {
                if (string.Equals(start.ClassName, shellClass, StringComparison.Ordinal))
                {
                    return InsertOutcome.Failed("デスクトップやタスクバーには入力できません。");
                }
            }

            ownIntegrity ??= NativeMethods.GetProcessIntegrityLevel((uint)Environment.ProcessId);
            int? appLevel = NativeMethods.GetProcessIntegrityLevel(start.ProcessId);
            int? fieldLevel = appLevel;
            if (now.FocusWindow != IntPtr.Zero)
            {
                NativeMethods.GetWindowThreadProcessId(now.FocusWindow, out uint fieldPid);
                if (fieldPid != start.ProcessId)
                    fieldLevel = fieldPid == 0 ? null : NativeMethods.GetProcessIntegrityLevel(fieldPid);
            }
            return CheckField(start.FocusWindow, startFocus, nowFocus, ownIntegrity, appLevel, fieldLevel);
        }

        internal static InsertOutcome? CheckField(IntPtr field, FocusedElementInfo? startFocus, FocusedElementInfo? nowFocus,
            int? ownLevel, int? appLevel, int? fieldLevel)
        {
            // UI Automation itself can fail across a privilege boundary. A missing
            // token is not evidence of elevation, but isn't safe to type into either.
            if (appLevel > ownLevel || fieldLevel > ownLevel)
            {
                const int HighIntegrity = 0x3000;
                return InsertOutcome.Blocked(appLevel >= HighIntegrity || fieldLevel >= HighIntegrity
                    ? "管理者として実行中のアプリには入力できません。"
                    : UnverifiedField);
            }
            if (ownLevel == null || appLevel == null || fieldLevel == null)
                return InsertOutcome.Blocked(UnverifiedField);

            // Multiple web fields can share a window handle. Only native edit controls
            // have an independent HWND and their own password/read-only style checks.
            if (!EditControlInsertion.IsStandardEdit(field) &&
                (startFocus?.RuntimeId is not { Length: > 0 } || nowFocus?.RuntimeId is not { Length: > 0 }))
                return InsertOutcome.Blocked(UnverifiedField);

            if (startFocus?.ValueReadOnly == true && IsTextControl(startFocus.ControlTypeId) ||
                nowFocus?.ValueReadOnly == true && IsTextControl(nowFocus.ControlTypeId))
                return InsertOutcome.Failed("選ばれている欄は読み取り専用です。");
            FocusedElementInfo? focus = nowFocus ?? startFocus;
            if (focus != null)
            {
                if (!focus.IsEnabled)
                {
                    return InsertOutcome.Failed("選ばれている欄は入力できない状態です。");
                }

                if (focus.ValueReadOnly != false && Array.IndexOf(NonTextControlTypes, focus.ControlTypeId) >= 0)
                {
                    return InsertOutcome.Failed("文字を入力できる欄が選ばれていません。");
                }
            }

            return null;
        }

        private static bool IsTextControl(int controlTypeId)
        {
            return controlTypeId == ControlType.Edit.Id || controlTypeId == ControlType.Document.Id;
        }
    }
}
