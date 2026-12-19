using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace KoeType.Desktop
{
    internal enum CopilotKeyNotice
    {
        None,
        Pressed,
        Released,
    }

    internal readonly struct CopilotKeyDecision
    {
        public CopilotKeyDecision(bool suppress, CopilotKeyNotice notice)
        {
            Suppress = suppress;
            Notice = notice;
        }

        /// <summary>True when the event must not reach other apps or the shell.</summary>
        public bool Suppress { get; }

        public CopilotKeyNotice Notice { get; }
    }

    /// <summary>
    /// Decides which keyboard events belong to the Copilot key (Win+Shift+F23).
    /// Only F23 is ever suppressed; Win and Shift pass through untouched.
    /// </summary>
    internal sealed class CopilotKeyFilter
    {
        public const int VK_F23 = 0x86;
        public const int VK_LWIN = 0x5B;
        public const int VK_RWIN = 0x5C;

        private volatile bool down;
        private bool suppressRelease;

        public bool IsDown => down;

        public static bool IsRelevant(int vk)
        {
            return vk == VK_F23 || vk == VK_LWIN || vk == VK_RWIN;
        }

        /// <param name="win">A Win key was already held before this key-down.</param>
        public CopilotKeyDecision Process(int vk, bool isDown, bool win, bool shift, bool control, bool alt)
        {
            if (vk == VK_F23)
            {
                if (isDown)
                {
                    if (down)
                    {
                        return new CopilotKeyDecision(true, CopilotKeyNotice.None);
                    }

                    suppressRelease = win && shift && !control && !alt;
                    if (suppressRelease)
                    {
                        down = true;
                        return new CopilotKeyDecision(true, CopilotKeyNotice.Pressed);
                    }

                    return new CopilotKeyDecision(false, CopilotKeyNotice.None);
                }

                if (suppressRelease)
                {
                    bool wasDown = down;
                    down = false;
                    suppressRelease = false;
                    return new CopilotKeyDecision(true, wasDown ? CopilotKeyNotice.Released : CopilotKeyNotice.None);
                }

                return new CopilotKeyDecision(false, CopilotKeyNotice.None);
            }

            if ((vk == VK_LWIN || vk == VK_RWIN) && down && (!isDown || !win))
            {
                // A fresh Win-down also recovers a release missed while the desktop was locked.
                down = false;
                return new CopilotKeyDecision(false, CopilotKeyNotice.Released);
            }

            return new CopilotKeyDecision(false, CopilotKeyNotice.None);
        }

        public void Reset()
        {
            down = false;
            suppressRelease = false;
        }
    }

    /// <summary>
    /// Low-level keyboard hook, active only while the Copilot key is selected or a new key is being chosen.
    /// It runs on its own thread so a busy UI thread never delays system-wide typing, looks only at
    /// F23 and the Win keys (nothing is recorded), and posts presses to the owner window.
    /// </summary>
    internal sealed class CopilotKeyHook : IDisposable
    {
        public const int NoticePressed = 1;
        public const int NoticeReleased = 0;

        private readonly IntPtr target;
        private readonly int message;
        private int nextPressCookie;
        private int heldPressCookie;
        private readonly CopilotKeyFilter filter = new CopilotKeyFilter();
        private readonly Native.LowLevelKeyboardProc proc;
        private readonly ManualResetEventSlim ready = new ManualResetEventSlim(false);
        private Thread? thread;
        private volatile uint threadId;
        private volatile bool installed;
        private volatile bool disposed;

        // If F23 is swallowed, the shell can see only a standalone Win release and open Start.
        // A reserved, non-printing key-up marks the shortcut as handled (as in PowerToys).
        private static readonly NativeMethods.INPUT[] MenuMask =
        {
            new() { type = NativeMethods.INPUT_KEYBOARD, U = new NativeMethods.InputUnion
                { ki = new NativeMethods.KEYBDINPUT { wVk = 0xFF, dwFlags = NativeMethods.KEYEVENTF_KEYUP } } }
        };
        private static readonly int InputSize = Marshal.SizeOf<NativeMethods.INPUT>();

        /// <param name="cookie">A positive shortcut registration or a negative key-capture session.</param>
        public CopilotKeyHook(IntPtr target, int message, int cookie)
        {
            this.target = target;
            this.message = message;
            nextPressCookie = cookie;
            proc = HookProc;
        }

        public bool IsInstalled => installed;

        public int LastError { get; private set; }

        /// <summary>
        /// Route future presses to this registration. An already held key keeps its original cookie on release.
        /// </summary>
        public void SetNextPressCookie(int cookie)
        {
            Volatile.Write(ref nextPressCookie, cookie);
        }

        /// <summary>True while the Copilot key is physically held, as seen by the hook.</summary>
        public bool IsDown => installed && filter.IsDown && (IsAsyncDown(CopilotKeyFilter.VK_LWIN) || IsAsyncDown(CopilotKeyFilter.VK_RWIN));

        public bool Start()
        {
            if (disposed || thread != null)
            {
                return installed;
            }

            thread = new Thread(Run)
            {
                IsBackground = true,
                Name = "KoeType.CopilotKey",
                Priority = ThreadPriority.AboveNormal,
            };
            thread.Start();
            ready.Wait(TimeSpan.FromSeconds(5));
            return installed;
        }

        public void Dispose()
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            if (thread != null)
            {
                uint id = threadId;
                if (id != 0)
                {
                    Native.PostThreadMessage(id, Native.WM_QUIT, IntPtr.Zero, IntPtr.Zero);
                }

                if (!thread.Join(TimeSpan.FromSeconds(2)))
                {
                    DesktopLog.Info("Copilot キーの監視スレッドが時間内に終了しませんでした。");
                    return; // Run may still need to signal ready; its own finally releases the hook.
                }
            }

            installed = false;
            filter.Reset();
            ready.Dispose();
        }

        private void Run()
        {
            IntPtr hook = IntPtr.Zero;
            try
            {
                // Create this thread's message queue before announcing it can receive WM_QUIT.
                Native.PeekMessage(out _, IntPtr.Zero, 0, 0, Native.PM_NOREMOVE);
                threadId = Native.GetCurrentThreadId();
                if (disposed) return;
                hook = Native.SetWindowsHookEx(Native.WH_KEYBOARD_LL, proc, Native.GetModuleHandle(null), 0);
                if (hook == IntPtr.Zero)
                {
                    LastError = Marshal.GetLastWin32Error();
                    return;
                }

                installed = true;
                ready.Set();
                while (!disposed && Native.GetMessage(out _, IntPtr.Zero, 0, 0) > 0)
                {
                }
            }
            finally
            {
                installed = false;
                if (hook != IntPtr.Zero)
                {
                    Native.UnhookWindowsHookEx(hook);
                }

                if (filter.IsDown)
                {
                    filter.Reset();
                    Native.PostMessage(target, message, new IntPtr(NoticeReleased), new IntPtr(heldPressCookie));
                }

                threadId = 0;
                ready.Set();
            }
        }

        private IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (!disposed && nCode == Native.HC_ACTION)
            {
                int msg = wParam.ToInt32();
                bool isDown = msg == Native.WM_KEYDOWN || msg == Native.WM_SYSKEYDOWN;
                bool isUp = msg == Native.WM_KEYUP || msg == Native.WM_SYSKEYUP;
                int vk = Marshal.ReadInt32(lParam);
                if ((isDown || isUp) && CopilotKeyFilter.IsRelevant(vk))
                {
                    bool modifiersNeeded = isDown && vk == CopilotKeyFilter.VK_F23;
                    CopilotKeyDecision decision = filter.Process(
                        vk,
                        isDown,
                        isDown && (IsAsyncDown(CopilotKeyFilter.VK_LWIN) || IsAsyncDown(CopilotKeyFilter.VK_RWIN)),
                        modifiersNeeded && IsAsyncDown(Native.VK_SHIFT),
                        modifiersNeeded && IsAsyncDown(Native.VK_CONTROL),
                        modifiersNeeded && IsAsyncDown(Native.VK_MENU));
                    if (decision.Notice != CopilotKeyNotice.None)
                    {
                        bool pressed = decision.Notice == CopilotKeyNotice.Pressed;
                        if (pressed)
                        {
                            heldPressCookie = Volatile.Read(ref nextPressCookie);
                            NativeMethods.SendInput(1, MenuMask, InputSize);
                        }
                        else if (heldPressCookie < 0)
                        {
                            // The very next press can use the selected key even before the UI gets this release.
                            // Do not disarm a newer capture that started while the previous key was held.
                            Interlocked.CompareExchange(ref nextPressCookie, -heldPressCookie, heldPressCookie);
                        }

                        Native.PostMessage(target, message, new IntPtr(pressed ? NoticePressed : NoticeReleased), new IntPtr(heldPressCookie));
                    }

                    if (decision.Suppress)
                    {
                        return new IntPtr(1);
                    }
                }
            }

            return Native.CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
        }

        private static bool IsAsyncDown(int vk)
        {
            return (Native.GetAsyncKeyState(vk) & 0x8000) != 0;
        }

        internal static class Native
        {
            public const int WH_KEYBOARD_LL = 13;
            public const int WH_MOUSE_LL = 14;
            public const int HC_ACTION = 0;
            public const int WM_KEYDOWN = 0x0100;
            public const int WM_KEYUP = 0x0101;
            public const int WM_SYSKEYDOWN = 0x0104;
            public const int WM_SYSKEYUP = 0x0105;
            public const uint WM_QUIT = 0x0012;
            public const uint PM_NOREMOVE = 0x0000;
            public const int VK_SHIFT = 0x10;
            public const int VK_CONTROL = 0x11;
            public const int VK_MENU = 0x12;

            public delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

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

            [DllImport("user32.dll", EntryPoint = "SetWindowsHookExW", SetLastError = true)]
            public static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

            [DllImport("user32.dll", SetLastError = true)]
            [return: MarshalAs(UnmanagedType.Bool)]
            public static extern bool UnhookWindowsHookEx(IntPtr hhk);

            [DllImport("user32.dll")]
            public static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

            [DllImport("user32.dll")]
            public static extern short GetAsyncKeyState(int vKey);

            [DllImport("user32.dll", EntryPoint = "PostMessageW", SetLastError = true)]
            [return: MarshalAs(UnmanagedType.Bool)]
            public static extern bool PostMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

            [DllImport("user32.dll", EntryPoint = "PostThreadMessageW", SetLastError = true)]
            [return: MarshalAs(UnmanagedType.Bool)]
            public static extern bool PostThreadMessage(uint idThread, uint msg, IntPtr wParam, IntPtr lParam);

            [DllImport("user32.dll", EntryPoint = "GetMessageW")]
            public static extern int GetMessage(out MSG msg, IntPtr hWnd, uint filterMin, uint filterMax);

            [DllImport("user32.dll", EntryPoint = "PeekMessageW")]
            [return: MarshalAs(UnmanagedType.Bool)]
            public static extern bool PeekMessage(out MSG msg, IntPtr hWnd, uint filterMin, uint filterMax, uint remove);

            [DllImport("kernel32.dll")]
            public static extern uint GetCurrentThreadId();

            [DllImport("kernel32.dll", EntryPoint = "GetModuleHandleW", CharSet = CharSet.Unicode)]
            public static extern IntPtr GetModuleHandle(string? moduleName);
        }
    }
}
