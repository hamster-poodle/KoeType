using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace KoeType.Desktop;

// One recording, one target. Keep Space from recording through review;
// reserve the other keys at stop, before recognition can finish.
internal sealed class SpellingKeys : NativeWindow, IDisposable
{
    private readonly TargetSnapshot target;
    private readonly Task<FocusedElementInfo?> original;
    private readonly bool nativeField;
    private readonly System.Windows.Forms.Timer watch = new() { Interval = 45 };
    private readonly CancellationTokenSource lost = new();
    private readonly Channel<Keys> commands = Channel.CreateUnbounded<Keys>();
    private readonly List<int> registered = [];
    private Action? stopRecording;
    private long nextCheck;
    private bool disposed;

    public bool FullReviewRequested { get; private set; }
    public bool CanConfirm => registered.Contains((int)Keys.Enter);
    public bool Showing { get; set; }
    public InsertOutcome? Failure { get; private set; }
    public CancellationToken Lost => lost.Token;

    public SpellingKeys(TargetSnapshot target, Task<FocusedElementInfo?> original)
    {
        this.target = target;
        this.original = original;
        nativeField = EditControlInsertion.IsStandardEdit(target.FocusWindow);
        CreateHandle(new CreateParams { Caption = "KoeType.Spelling", Parent = NativeMethods.HWND_MESSAGE });
        watch.Tick += WatchTarget;
    }

    public void Arm(Action stop)
    {
        if (target.IsEmpty || target.IsOwnProcess || !CheckTarget()) return;
        stopRecording = stop;
        Register(Keys.Space);
        watch.Start();
    }

    private void Register(Keys key, bool shift = false)
    {
        int id = (int)key + (shift ? 256 : 0);
        uint mod = NativeMethods.MOD_NOREPEAT | (shift ? NativeMethods.MOD_SHIFT : 0);
        if (!registered.Contains(id) && NativeMethods.RegisterHotKey(Handle, id, mod, (uint)key))
            registered.Add(id);
    }

    public void PrepareReview()
    {
        stopRecording = null;
        if (target.IsEmpty || target.IsOwnProcess || !CheckTarget()) return;
        // Reserve Enter before we know if any words need confirmation.
        Register(Keys.Enter);
        Register(Keys.Space);
        Register(Keys.Space, shift: true);
        Register(Keys.Left);
        Register(Keys.Right);
        Register(Keys.Up);
        Register(Keys.Down);
        watch.Start();
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg != NativeMethods.WM_HOTKEY) { base.WndProc(ref m); return; }
        int id = m.WParam.ToInt32();
        if (!registered.Contains(id) || !CheckTarget()) return;
        if (!Showing)
        {
            // Before the strip appears, Space requests all editable words.
            // Once visible, Space only cycles the highlighted word's choices.
            if (id == (int)Keys.Space)
            {
                FullReviewRequested = true;
                stopRecording?.Invoke();
            }
            return;
        }
        Send(id >= 256 ? Keys.Up : (Keys)id);
    }

    public void Send(Keys key) => commands.Writer.TryWrite(key);
    public ValueTask<Keys> NextAsync(CancellationToken token) => commands.Reader.ReadAsync(token);

    public bool CheckTarget()
    {
        if (disposed || Failure != null) return false;
        var now = TargetSnapshot.Capture();
        if (now.Foreground == target.Foreground && now.ProcessId == target.ProcessId &&
            now.ThreadId == target.ThreadId && now.FocusWindow == target.FocusWindow && !now.InMenu) return true;
        Fail("入力欄の選択が変わったため、入力していません。");
        return false;
    }

    private async void WatchTarget(object? sender, EventArgs e)
    {
        if (!CheckTarget() || !original.IsCompletedSuccessfully || Environment.TickCount64 < nextCheck) return;
        var focus = original.Result;
        if (focus?.IsPassword == true || focus?.IsEnabled == false)
        {
            Fail(focus.IsPassword ? "パスワード欄には入力しません。" : "選ばれている欄は入力できない状態です。");
            return;
        }
        // Web fields can share an HWND. Final insertion also checks the UIA
        // identity again, independently of this early release of the keys.
        if (nativeField || focus?.RuntimeId is not { Length: > 0 }) return;
        nextCheck = long.MaxValue;
        var current = await FocusedElementInfo.QueryAsync(TimeSpan.FromMilliseconds(400));
        if (disposed) return;
        if (current != null && (!focus.SameElementAs(current) || current.IsPassword || !current.IsEnabled))
            Fail("入力欄の選択が変わったため、入力していません。");
        nextCheck = Environment.TickCount64 + 250;
    }

    private void Release()
    {
        watch.Stop();
        foreach (int id in registered) NativeMethods.UnregisterHotKey(Handle, id);
        registered.Clear();
    }

    private void Fail(string reason)
    {
        Failure = InsertOutcome.Failed(reason);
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
