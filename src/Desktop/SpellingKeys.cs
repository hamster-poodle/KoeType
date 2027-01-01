using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using System.Windows.Automation;
using System.Windows.Forms;
using Hamster.Spelling;
using Input = KoeType.Desktop.CopilotKeyHook.Native;

namespace KoeType.Desktop;

// Only conversion actions enter the queue. Ordinary typing always reaches
// the original app, unmodified, and ends our ownership before Windows delivers it.
internal sealed class SpellingKeys : NativeWindow, IDisposable
{
    internal readonly record struct Command(Keys Key, ReviewWord? Word = null, int Candidate = -1);
    private readonly TargetSnapshot target;
    public Task<FocusedElementInfo?> Original { get; }
    private readonly bool nativeField;
    private readonly TaskCompletionSource<RecordingPosition?> opening = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private AutomationElement? originalElement;
    private uint capturedAt;
    private bool away, inserting;
    private readonly System.Windows.Forms.Timer watch = new() { Interval = 45 };
    private readonly CancellationTokenSource lost = new();
    private readonly Channel<Command> commands = Channel.CreateUnbounded<Command>();
    private readonly List<int> registered = [];
    private readonly Input.LowLevelKeyboardProc keyboard, mouse;
    private readonly WinEventProc focusChanged;
    private IntPtr keyboardHook, mouseHook, focusHook;
    private long nextCheck;
    private volatile bool stopped;
    private bool disposed, finishing, resize;

    public bool Active => !stopped && keyboardHook != IntPtr.Zero;
    public bool Accepted { get; private set; }
    public Replacement? Editing { get; set; }
    public IntPtr Menu { get; set; }
    public InsertOutcome? Failure { get; private set; }
    public CancellationToken Lost => lost.Token;

    private delegate void WinEventProc(IntPtr hook, uint evt, IntPtr window, int obj, int child, uint thread, uint time);
    [DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, WinEventProc callback, uint pid, uint thread, uint flags);
    [DllImport("user32.dll")]
    private static extern bool UnhookWinEvent(IntPtr hook);

    [DllImport("oleacc.dll")]
    private static extern int AccessibleObjectFromEvent(IntPtr window, uint obj, uint child,
        [MarshalAs(UnmanagedType.Interface)] out Accessibility.IAccessible element,
        [MarshalAs(UnmanagedType.Struct)] out object index);

    private static bool IsDocument(IntPtr window, int child)
    {
        try
        {
            return AccessibleObjectFromEvent(window, unchecked((uint)-4), unchecked((uint)child), out var element, out var id) == 0 &&
                element.get_accRole(id) is int role && role == (int)AccessibleRole.Document;
        }
        catch (Exception) { return false; }
    }

    public SpellingKeys(TargetSnapshot target, Action<AutomationElement?, FocusedElementInfo?>? afterQuery)
    {
        this.target = target;
        keyboard = OnKey;
        mouse = OnMouse;
        nativeField = EditControlInsertion.IsStandardEdit(target.FocusWindow);
        // Web editors share an HWND. A slow first UIA request may return the *next* field.
        const uint Destroy = 0x8001, Show = 0x8002, Hide = 0x8003, Focus = 0x8005, ValueChange = 0x800E;
        const int Client = -4;
        bool chromium = NativeMethods.GetWindowClassName(target.FocusWindow).StartsWith("Chrome_WidgetWin_", StringComparison.Ordinal);
        var ready = chromium ? new TaskCompletionSource<(IntPtr, uint)>(TaskCreationOptions.RunContinuationsAsynchronously) : null;
        IntPtr renderer = IntPtr.Zero;
        int shown = 0;
        focusChanged = (hook, evt, window, obj, child, _, time) =>
        {
            if (hook != focusHook || stopped) return;
            if (evt == Destroy && obj == 0 && (window == target.FocusWindow || window == target.Foreground))
            {
                Fail(InsertOutcome.Blocked(TargetGuard.UnverifiedField));
                return;
            }
            // An edit between EM_GETSEL and the opening text check invalidates
            // the saved offsets, even if the replacement has the same length.
            if (evt == ValueChange && window == target.FocusWindow && obj == Client &&
                Position is not { CheckingDispatch: true } &&
                (!opening.Task.IsCompleted || unchecked((int)(time - capturedAt)) <= 0))
            {
                Fail(InsertOutcome.Blocked(TargetGuard.UnverifiedField));
                return;
            }
            // Chromium replaces its placeholder tree on first UIA access. The
            // whole sequence can be delivered after the query has returned.
            if (ready != null && !ready.Task.IsCompleted && obj == Client && child < 0 &&
                (Original is not { IsCompletedSuccessfully: true } ||
                 Original.Result is { } first && unchecked((int)(time - first.QueriedAt)) <= 0))
            {
                if (evt == Hide &&
                    NativeMethods.GetWindowClassName(window) == "Chrome_RenderWidgetHostHWND" &&
                    NativeMethods.IsChild(target.FocusWindow, window))
                {
                    renderer = window;
                    shown = 0;
                }
                if (renderer != IntPtr.Zero && window == renderer)
                {
                    if (evt == Show) shown = child;
                    if (evt == Focus && shown != 0 && shown != child && IsDocument(window, shown) &&
                        ready.TrySetResult((target.FocusWindow, time))) return;
                }
            }
            if (evt != Focus || nativeField) return;
            // A refocus notification alone doesn't identify a new editor. A
            // captured position must still pass the final UIA and text checks.
            if (inserting && Position is { CheckingDispatch: false } &&
                unchecked((int)(time - capturedAt)) > 0 && SameWindow()) return;
            Leave(time);
        };
        if (!target.IsOwnProcess && target.FocusWindow != IntPtr.Zero)
        {
            uint thread = NativeMethods.GetWindowThreadProcessId(target.FocusWindow, out uint pid);
            if (thread != 0 && pid != 0)
                focusHook = SetWinEventHook(Destroy, nativeField ? ValueChange : Focus, IntPtr.Zero, focusChanged, pid, thread, 0);
        }
        if (focusHook == IntPtr.Zero && !nativeField)
        {
            Original = Task.FromResult<FocusedElementInfo?>(null);
            opening.SetResult(null);
        }
        else
        {
            var initial = nativeField && focusHook != IntPtr.Zero && !target.InMenu
                ? DictationRange.OpeningSelection(target) : null;
            Original = FocusedElementInfo.BeginQuery((element, info) =>
            {
                RecordingPosition? position = null;
                try
                {
                    if (!stopped && !target.IsOwnProcess && !target.InMenu && focusHook != IntPtr.Zero &&
                        (!nativeField || initial.HasValue))
                    {
                        position = RecordingPosition.Capture(target, info, element, initial);
                        originalElement = element;
                        capturedAt = unchecked((uint)Environment.TickCount);
                    }
                }
                finally { opening.SetResult(position); }
                afterQuery?.Invoke(element, info);
            }, ready?.Task);
        }
        CreateHandle(new CreateParams { Caption = "KoeType.Spelling", Parent = NativeMethods.HWND_MESSAGE });
        watch.Tick += WatchTarget;
        if (!target.IsEmpty && !target.IsOwnProcess && CheckTarget()) watch.Start();
    }

    // Until the opening selection is known, another editor in the same HWND
    // could be mistaken for the original. WinEvents can arrive after the query.
    private void Leave(uint? eventTime = null)
    {
        if (inserting || Position == null ||
            eventTime.HasValue && unchecked((int)(eventTime.Value - capturedAt)) <= 0)
        {
            Fail(InsertOutcome.Blocked("入力欄の選択が変わったため、入力していません。"));
            return;
        }
        away = true;
        Unregister();
    }

    public RecordingPosition? Position => opening.Task.IsCompletedSuccessfully ? opening.Task.Result : null;

    public async Task<bool> WaitForOpeningAsync(CancellationToken token)
    {
        try
        {
            await opening.Task.WaitAsync(FocusedElementInfo.OpeningTimeout, token);
            return !stopped && !token.IsCancellationRequested;
        }
        catch (TimeoutException) { return false; }
        catch (OperationCanceledException) { return false; }
    }

    public bool Away => away || !SameWindow();

    public async Task<bool> ReturnAsync(bool moved, CancellationToken token)
    {
        try
        {
            var original = Original.Result;
            if (stopped || token.IsCancellationRequested) return false;
            if (!away && moved) Leave();
            if (stopped) return false;
            if (away)
            {
                if (Position == null || !target.CanReturnTo()) return false;
                if (NativeMethods.GetForegroundWindow() != target.Foreground)
                {
                    NativeMethods.SetForegroundWindow(target.Foreground);
                    if (!await WaitForFocusAsync(() => NativeMethods.GetForegroundWindow() == target.Foreground, token))
                        return false;
                }

                // A window can restore its last focused child by itself. Only
                // request a change if the remembered editor is not that child.
                if (!await Task.Run(async () =>
                {
                    if (SameWindow() && (nativeField || original?.SameElementAsCurrent() == true)) return true;
                    var field = nativeField ? AutomationElement.FromHandle(target.FocusWindow) : originalElement;
                    if (field == null || !field.Current.IsEnabled || field.Current.IsPassword ||
                        stopped || token.IsCancellationRequested || NativeMethods.GetForegroundWindow() != target.Foreground ||
                        !target.CanReturnTo()) return false;
                    field.SetFocus();
                    return await WaitForFocusAsync(() => SameWindow() &&
                        (nativeField || original?.SameElementAsCurrent() == true), token);
                }, token).WaitAsync(TimeSpan.FromMilliseconds(1200), token)) return false;
            }
            if (stopped || token.IsCancellationRequested || !CheckTarget()) return false;
            away = false;
            inserting = true;
            nextCheck = 0;
            ProtectDuringRecognition();
            return true;
        }
        catch (Exception) { return false; }
    }

    private static async Task<bool> WaitForFocusAsync(Func<bool> ready, CancellationToken token)
    {
        long until = Environment.TickCount64 + 500;
        while (!ready())
        {
            if (Environment.TickCount64 >= until) return false;
            await Task.Delay(10, token);
        }
        return true;
    }

    private void ReleaseFocusHook()
    {
        if (focusHook != IntPtr.Zero) UnhookWinEvent(focusHook);
        focusHook = IntPtr.Zero;
    }

    private void Register(Keys key, bool shift = false)
    {
        int id = (int)key + (shift ? 256 : 0);
        uint mod = NativeMethods.MOD_NOREPEAT | (shift ? NativeMethods.MOD_SHIFT : 0);
        if (!registered.Contains(id) && NativeMethods.RegisterHotKey(Handle, id, mod, (uint)key))
            registered.Add(id);
    }

    // Do not let an early Enter submit a chat while recognition is still running.
    public void ProtectDuringRecognition()
    {
        if (target.IsEmpty || target.IsOwnProcess || stopped || away || !SameWindow() || registered.Count != 0) return;
        Register(Keys.Enter);
        Register(Keys.Space);
        Register(Keys.Space, shift: true);
        Register(Keys.Left);
        Register(Keys.Right);
        Register(Keys.Up);
        Register(Keys.Down);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg != NativeMethods.WM_HOTKEY) base.WndProc(ref m);
    }

    public void AfterDispatch(bool selectable, bool canResize)
    {
        inserting = true;
        ReleaseFocusHook();
        if (stopped || Active || !CheckTarget()) return;
        Unregister();
        if (!selectable) return;
        resize = canResize;
        var module = Input.GetModuleHandle(null);
        keyboardHook = Input.SetWindowsHookEx(Input.WH_KEYBOARD_LL, keyboard, module, 0);
        mouseHook = Input.SetWindowsHookEx(Input.WH_MOUSE_LL, mouse, module, 0);
        if (keyboardHook == IntPtr.Zero || mouseHook == IntPtr.Zero) Stop(false);
    }

    public IAsyncEnumerable<Command> Commands => commands.Reader.ReadAllAsync();
    public void Click(ReviewWord word, int candidate)
    {
        if (Active && !finishing) commands.Writer.TryWrite(new(Keys.None, word, candidate));
    }

    private IntPtr OnKey(int code, IntPtr message, IntPtr data)
    {
        if (code == Input.HC_ACTION && Active &&
            message.ToInt32() is Input.WM_KEYDOWN or Input.WM_SYSKEYDOWN &&
            Marshal.ReadIntPtr(data, 16) != TextInsertion.InputMarker)
        {
            var key = (Keys)Marshal.ReadInt32(data);
            if (!HotkeyGesture.IsModifierKey(key))
            {
                if (!SameWindow()) Stop(false);
                else
                {
                    bool shift = NativeMethods.IsKeyDown(NativeMethods.VK_SHIFT);
                    bool shortcut = NativeMethods.IsKeyDown(NativeMethods.VK_CONTROL) ||
                        NativeMethods.IsKeyDown(NativeMethods.VK_MENU) ||
                        NativeMethods.IsKeyDown(NativeMethods.VK_LWIN) || NativeMethods.IsKeyDown(NativeMethods.VK_RWIN);
                    bool convert = shift
                        ? key == Keys.Space || resize && key is Keys.Left or Keys.Right
                        : key is Keys.Space or Keys.Left or Keys.Right or Keys.Up or Keys.Down or Keys.Enter or Keys.Escape;
                    if (!shortcut && convert)
                    {
                        if (!finishing)
                        {
                            finishing = key is Keys.Enter or Keys.Escape;
                            commands.Writer.TryWrite(new(!shift ? key : key == Keys.Space ? Keys.Up : Keys.Shift | key));
                        }
                        return 1;
                    }
                    // Navigation, undo, mode switches and a new recording keep
                    // the visible text but should not teach a spelling.
                    Stop(!shortcut && key is >= Keys.D0 and <= Keys.Z or
                        >= Keys.NumPad0 and <= Keys.Divide or >= Keys.OemSemicolon and <= Keys.OemBackslash or Keys.Packet);
                    if (Editing is { } pending) pending.Range.Interrupt(pending.Expected);
                }
            }
        }
        return Input.CallNextHookEx(IntPtr.Zero, code, message, data);
    }

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(NativeMethods.POINT point);

    private IntPtr OnMouse(int code, IntPtr message, IntPtr data)
    {
        if (code == Input.HC_ACTION && Active && message.ToInt32() is 0x201 or 0x204 or 0x207 or 0x20B)
        {
            var hit = WindowFromPoint(Marshal.PtrToStructure<NativeMethods.POINT>(data));
            if (Menu == IntPtr.Zero || (hit != Menu && !NativeMethods.IsChild(Menu, hit))) Stop(false);
        }
        return Input.CallNextHookEx(IntPtr.Zero, code, message, data);
    }

    public void Stop(bool accept)
    {
        if (stopped) return;
        Accepted = accept;
        stopped = true;
        commands.Writer.TryComplete();
    }

    private bool SameWindow()
    {
        if (NativeMethods.GetForegroundWindow() != target.Foreground) return false;
        var info = new NativeMethods.GUITHREADINFO { cbSize = (uint)Marshal.SizeOf<NativeMethods.GUITHREADINFO>() };
        return NativeMethods.GetGUIThreadInfo(target.ThreadId, ref info) && info.hwndFocus == target.FocusWindow &&
            (info.flags & (NativeMethods.GUI_INMENUMODE | NativeMethods.GUI_POPUPMENUMODE)) == 0;
    }

    public bool CheckTarget()
    {
        if (stopped || disposed || Failure != null) return false;
        if (Original.IsCompletedSuccessfully && Original.Result is { } field && !CheckField(field)) return false;
        var now = TargetSnapshot.Capture();
        if (now.Foreground == target.Foreground && now.ProcessId == target.ProcessId &&
            now.ThreadId == target.ThreadId && now.FocusWindow == target.FocusWindow && !now.InMenu) return true;
        Fail(InsertOutcome.Blocked("入力欄の選択が変わったため、入力していません。"));
        return false;
    }

    private async void WatchTarget(object? sender, EventArgs e)
    {
        if (stopped || disposed || away) return;
        if (!SameWindow()) { Leave(); return; }
        if (!CheckTarget() || !Original.IsCompletedSuccessfully || Environment.TickCount64 < nextCheck) return;
        var focus = Original.Result;
        // Web fields can share an HWND. Final insertion also checks the UIA
        // identity again, independently of this early release of the keys.
        if (nativeField || focus?.RuntimeId is not { Length: > 0 }) return;
        nextCheck = long.MaxValue;
        bool wasInserting = inserting;
        var current = await FocusedElementInfo.QueryAsync(TimeSpan.FromMilliseconds(400));
        if (disposed || stopped || away || wasInserting != inserting) return;
        if (current != null && focus.DifferentElementFrom(current)) Leave();
        else if (current != null) CheckField(current);
        nextCheck = Environment.TickCount64 + 250;
    }

    private bool CheckField(FocusedElementInfo field)
    {
        if (field.IsEnabled && !field.IsPassword) return true;
        Fail(InsertOutcome.Failed(field.IsPassword ? "パスワード欄には入力しません。" : "選ばれている欄は入力できない状態です。"));
        return false;
    }

    private void Unregister()
    {
        foreach (int id in registered) NativeMethods.UnregisterHotKey(Handle, id);
        registered.Clear();
    }

    private void Release()
    {
        Stop(false);
        watch.Stop();
        ReleaseFocusHook();
        Unregister();
        if (keyboardHook != IntPtr.Zero) Input.UnhookWindowsHookEx(keyboardHook);
        if (mouseHook != IntPtr.Zero) Input.UnhookWindowsHookEx(mouseHook);
        keyboardHook = mouseHook = IntPtr.Zero;
    }

    private void Fail(InsertOutcome outcome)
    {
        Failure = outcome;
        Release();
        lost.Cancel();
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Release();
        watch.Dispose();
        lost.Cancel();
        lost.Dispose();
        DestroyHandle();
    }
}
