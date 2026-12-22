using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using System.Windows.Automation;
using System.Windows.Forms;
using Input = KoeType.Desktop.CopilotKeyHook.Native;

namespace KoeType.Desktop;

// Only conversion actions enter the queue. Ordinary typing always reaches
// the original app, unmodified, and ends our ownership before Windows delivers it.
internal sealed class SpellingKeys : NativeWindow, IDisposable
{
    internal readonly record struct Command(Keys Key, int Word = -1, int Candidate = -1);
    private readonly TargetSnapshot target;
    public Task<FocusedElementInfo?> Original { get; }
    private readonly bool nativeField;
    private readonly System.Windows.Forms.Timer watch = new() { Interval = 45 };
    private readonly CancellationTokenSource lost = new();
    private readonly Channel<Command> commands = Channel.CreateUnbounded<Command>();
    private readonly List<int> registered = [];
    private readonly Input.LowLevelKeyboardProc keyboard, mouse;
    private readonly WinEventProc focusChanged;
    private IntPtr keyboardHook, mouseHook, focusHook;
    private long nextCheck;
    private volatile bool stopped;
    private bool disposed, finishing;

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

    public SpellingKeys(TargetSnapshot target, Action<AutomationElement?, FocusedElementInfo?>? afterQuery)
    {
        this.target = target;
        keyboard = OnKey;
        mouse = OnMouse;
        nativeField = EditControlInsertion.IsStandardEdit(target.FocusWindow);
        // Web editors share an HWND. A slow first UIA request may return the *next* field.
        const uint Show = 0x8002, Hide = 0x8003, Focus = 0x8005;
        const int Client = -4;
        bool chromium = NativeMethods.GetWindowClassName(target.FocusWindow).StartsWith("Chrome_WidgetWin_", StringComparison.Ordinal);
        var ready = chromium ? new TaskCompletionSource<IntPtr>(TaskCreationOptions.RunContinuationsAsynchronously) : null;
        IntPtr renderer = IntPtr.Zero;
        bool shown = false;
        focusChanged = (hook, evt, window, obj, child, _, _) =>
        {
            if (hook != focusHook || stopped) return;
            // Chromium replaces its placeholder tree (hide, show, focus) on first UIA access.
            if (ready != null && !ready.Task.IsCompleted && obj == Client && child < 0)
            {
                if (evt == Hide && Original is not { IsCompleted: true } &&
                    NativeMethods.GetWindowClassName(window) == "Chrome_RenderWidgetHostHWND" &&
                    NativeMethods.IsChild(target.Foreground, window))
                {
                    renderer = window;
                    shown = false;
                }
                if (renderer != IntPtr.Zero && window == renderer)
                {
                    if (evt == Show) shown = true;
                    if (evt == Focus && shown && ready.TrySetResult(target.FocusWindow)) return;
                }
            }
            if (evt == Focus) Fail(InsertOutcome.Blocked("入力欄の選択が変わったため、入力していません。"));
        };
        if (!nativeField && !target.IsOwnProcess && target.FocusWindow != IntPtr.Zero)
        {
            uint thread = NativeMethods.GetWindowThreadProcessId(target.FocusWindow, out uint pid);
            if (thread != 0 && pid != 0)
                focusHook = SetWinEventHook(chromium ? Show : Focus, Focus, IntPtr.Zero, focusChanged, pid, thread, 0);
        }
        Original = !nativeField && focusHook == IntPtr.Zero
            ? Task.FromResult<FocusedElementInfo?>(null)
            : FocusedElementInfo.BeginQuery(afterQuery, ready?.Task);
        CreateHandle(new CreateParams { Caption = "KoeType.Spelling", Parent = NativeMethods.HWND_MESSAGE });
        watch.Tick += WatchTarget;
        if (!target.IsEmpty && !target.IsOwnProcess && CheckTarget()) watch.Start();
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
        if (target.IsEmpty || target.IsOwnProcess || !CheckTarget()) return;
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

    public void AfterDispatch(bool selectable)
    {
        ReleaseFocusHook();
        if (stopped || Active || !CheckTarget()) return;
        Unregister();
        if (!selectable) return;
        var module = Input.GetModuleHandle(null);
        keyboardHook = Input.SetWindowsHookEx(Input.WH_KEYBOARD_LL, keyboard, module, 0);
        mouseHook = Input.SetWindowsHookEx(Input.WH_MOUSE_LL, mouse, module, 0);
        if (keyboardHook == IntPtr.Zero || mouseHook == IntPtr.Zero) Stop(false);
    }

    public IAsyncEnumerable<Command> Commands => commands.Reader.ReadAllAsync();
    public void Click(int word, int candidate)
    {
        if (Active && !finishing) commands.Writer.TryWrite(new(Keys.None, word, candidate));
    }

    private IntPtr OnKey(int code, IntPtr message, IntPtr data)
    {
        if (code == Input.HC_ACTION && Active &&
            message.ToInt32() is Input.WM_KEYDOWN or Input.WM_SYSKEYDOWN &&
            Marshal.ReadIntPtr(data, 16) != TextInsertion.PasteMarker)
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
                    bool convert = key is Keys.Space or Keys.Left or Keys.Right or Keys.Up or Keys.Down;
                    if (!shortcut && (!shift || key == Keys.Space) && (convert || key is Keys.Enter or Keys.Escape))
                    {
                        if (!finishing)
                        {
                            finishing = key is Keys.Enter or Keys.Escape;
                            commands.Writer.TryWrite(new(shift ? Keys.Up : key));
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
        if (!CheckTarget() || !Original.IsCompletedSuccessfully || Environment.TickCount64 < nextCheck) return;
        var focus = Original.Result;
        // Web fields can share an HWND. Final insertion also checks the UIA
        // identity again, independently of this early release of the keys.
        if (nativeField || focus?.RuntimeId is not { Length: > 0 }) return;
        nextCheck = long.MaxValue;
        var current = await FocusedElementInfo.QueryAsync(TimeSpan.FromMilliseconds(400));
        if (disposed || stopped) return;
        if (current != null && CheckField(current) && focus.DifferentElementFrom(current))
            Fail(InsertOutcome.Blocked("入力欄の選択が変わったため、入力していません。"));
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
