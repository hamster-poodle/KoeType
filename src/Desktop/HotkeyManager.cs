using System;
using System.Windows.Forms;

namespace KoeType.Desktop
{
    /// <summary>
    /// Owns the global shortcut (RegisterHotKey) on a message-only window.
    /// The Copilot key is reserved by the shell, so it is read with a low-level hook instead,
    /// installed only while it is the chosen shortcut or while a new key is being chosen.
    /// Esc is registered only while a dictation is in progress.
    /// </summary>
    internal sealed class HotkeyManager : NativeWindow, IDisposable
    {
        private const int DictationId = 0x4B01;
        private const int CancelId = 0x4B02;
        private const int ProbeId = 0x4B03;
        private const int AlternateDictationId = 0x4B04;
        private const int WM_COPILOTKEY = 0x8000 + 0x04B1; // WM_APP range

        private HotkeyGesture? gesture;
        private CopilotKeyHook? copilotHook;
        private int copilotCookie;
        private int registeredId = DictationId;
        private bool dictationRegistered;
        private bool dictationViaHook;
        private bool cancelRegistered;
        private bool suspended;
        private bool capturing;
        private bool disposed;

        public HotkeyManager()
        {
            CreateHandle(new CreateParams { Caption = "KoeType.Hotkeys", Parent = NativeMethods.HWND_MESSAGE });
        }

        public event EventHandler? DictationPressed;

        public event EventHandler? CancelPressed;

        public event EventHandler? RegistrationChanged;

        /// <summary>The Copilot key was pressed while a new key is being chosen (the shell never shows it to the window).</summary>
        public event EventHandler? CaptureCopilotPressed;

        /// <summary>The Copilot key pressed while choosing was released.</summary>
        public event EventHandler? CaptureCopilotReleased;

        /// <summary>The shortcut the user chose (may be unregistered if another app holds it).</summary>
        public HotkeyGesture? Gesture => gesture;

        // A newly captured key is reserved immediately, but cannot trigger dictation until released.
        public bool IsRegistered => dictationRegistered && !suspended;

        public bool IsSuspended => suspended;

        public bool TrySetDictationHotkey(HotkeyGesture value)
        {
            if (disposed || !value.IsValid)
            {
                return false;
            }

            if (dictationRegistered && gesture.HasValue && gesture.Value == value)
            {
                return true;
            }

            bool ok = RegisterDictation(value);
            if (ok || !gesture.HasValue)
            {
                // At startup keep the requested shortcut even if taken, so the UI can offer a retry.
                gesture = value;
            }

            RegistrationChanged?.Invoke(this, EventArgs.Empty);
            return ok;
        }

        /// <summary>Retries registering the chosen shortcut (e.g. after the other app released it).</summary>
        public bool RetryRegistration()
        {
            if (disposed || suspended || dictationRegistered || !gesture.HasValue)
            {
                return IsRegistered;
            }

            if (RegisterDictation(gesture.Value))
            {
                RegistrationChanged?.Invoke(this, EventArgs.Empty);
            }

            return dictationRegistered;
        }

        public bool IsAvailable(HotkeyGesture value)
        {
            if (!value.IsValid)
            {
                return false;
            }

            if (dictationRegistered && gesture.HasValue && gesture.Value == value)
            {
                return true;
            }

            return Probe(value);
        }

        /// <summary>
        /// Whether the shortcut key is held. The Copilot key's F23 is hidden from the system by the hook,
        /// so its state comes from the hook; other keys use the physical key state.
        /// </summary>
        public bool IsTriggerDown(int virtualKey)
        {
            if (virtualKey == CopilotKeyFilter.VK_F23 && dictationViaHook && copilotHook != null)
            {
                return copilotHook.IsDown;
            }

            return NativeMethods.IsKeyDown(virtualKey);
        }

        /// <summary>Temporarily releases the shortcut, e.g. while the user records a new one.</summary>
        public void Suspend()
        {
            if (disposed || suspended)
            {
                return;
            }

            suspended = true;
            UnregisterDictation();
            RegistrationChanged?.Invoke(this, EventArgs.Empty);
        }

        public void Resume()
        {
            if (disposed || !suspended)
            {
                return;
            }

            suspended = false;
            if (!dictationRegistered && gesture.HasValue)
            {
                RegisterDictation(gesture.Value);
            }

            RegistrationChanged?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>
        /// Releases the shortcut while the user presses a new one. The shell takes the Copilot key before any window
        /// sees it, so it is watched with the hook meanwhile and reported through <see cref="CaptureCopilotPressed"/>.
        /// </summary>
        public void BeginCapture()
        {
            if (disposed || capturing)
            {
                return;
            }

            capturing = true;
            Suspend();
            EnsureCopilotHook(beginCapture: true);
        }

        /// <summary>Ends <see cref="BeginCapture"/> and enables the chosen shortcut.</summary>
        public void EndCapture()
        {
            if (!capturing)
            {
                Resume();
                return;
            }

            capturing = false;
            copilotHook?.SetNextPressCookie(copilotCookie);

            Resume();
            ReleaseUnusedHook();
        }

        public void SetCancelEnabled(bool enabled)
        {
            if (disposed)
            {
                return;
            }

            if (enabled && !cancelRegistered)
            {
                cancelRegistered = NativeMethods.RegisterHotKey(Handle, CancelId, NativeMethods.MOD_NOREPEAT, NativeMethods.VK_ESCAPE);
            }
            else if (!enabled && cancelRegistered)
            {
                NativeMethods.UnregisterHotKey(Handle, CancelId);
                cancelRegistered = false;
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == NativeMethods.WM_HOTKEY)
            {
                int id = m.WParam.ToInt32();
                if (IsRegistered && !dictationViaHook && id == registeredId)
                {
                    DictationPressed?.Invoke(this, EventArgs.Empty);
                    return;
                }

                if (id == CancelId)
                {
                    CancelPressed?.Invoke(this, EventArgs.Empty);
                    return;
                }
            }

            if (m.Msg == WM_COPILOTKEY)
            {
                // Both edges carry the routing cookie from key-down. A cancelled capture or a press
                // queued before the picker opened cannot select a key in a later capture.
                if (copilotHook != null)
                {
                    int cookie = m.LParam.ToInt32();
                    bool pressed = m.WParam.ToInt32() == CopilotKeyHook.NoticePressed;
                    if (capturing && cookie == -copilotCookie)
                    {
                        (pressed ? CaptureCopilotPressed : CaptureCopilotReleased)?.Invoke(this, EventArgs.Empty);
                    }
                    else if (pressed && cookie == copilotCookie && IsRegistered && dictationViaHook)
                    {
                        DictationPressed?.Invoke(this, EventArgs.Empty);
                    }
                }

                return;
            }

            base.WndProc(ref m);
        }

        public void Dispose()
        {
            if (disposed)
            {
                return;
            }

            SetCancelEnabled(false);
            capturing = false;
            UnregisterDictation();
            ReleaseUnusedHook();
            disposed = true;
            DestroyHandle();
        }

        private bool RegisterDictation(HotkeyGesture value)
        {
            // Acquire the new shortcut before releasing the working one. If another app
            // owns the new combination, the old registration stays live throughout.
            if (value.IsCopilotKey)
            {
                // Reuses the hook watching a key being chosen, so a held Copilot key keeps its state.
                if (!EnsureCopilotHook())
                {
                    return false;
                }

                if (dictationRegistered && !dictationViaHook)
                {
                    NativeMethods.UnregisterHotKey(Handle, registeredId);
                }

                dictationViaHook = true;
                dictationRegistered = true;
                return true;
            }

            int nextId = registeredId == DictationId ? AlternateDictationId : DictationId;
            if (!Register(nextId, value))
            {
                return false;
            }

            UnregisterDictation();
            registeredId = nextId;
            dictationRegistered = true;
            return true;
        }

        private bool EnsureCopilotHook(bool beginCapture = false)
        {
            if (!beginCapture && copilotHook != null)
            {
                return true;
            }

            // A positive cookie routes a press to dictation; its negative partner routes one
            // press to this capture. A new capture invalidates old notices even if we reuse the hook.
            copilotCookie = copilotCookie == int.MaxValue ? 1 : copilotCookie + 1;
            int cookie = beginCapture ? -copilotCookie : copilotCookie;
            if (copilotHook != null)
            {
                copilotHook.SetNextPressCookie(cookie);
                return true;
            }

            CopilotKeyHook hook = new CopilotKeyHook(Handle, WM_COPILOTKEY, cookie);
            if (!hook.Start())
            {
                DesktopLog.Info("Copilot キーの監視を開始できませんでした (Win32 " + hook.LastError + ")。");
                hook.Dispose();
                return false;
            }

            copilotHook = hook;
            return true;
        }

        private void ReleaseUnusedHook()
        {
            if (copilotHook == null || capturing || dictationViaHook)
            {
                return;
            }

            CopilotKeyHook hook = copilotHook;
            copilotHook = null;
            hook.Dispose();
        }

        private bool Register(int id, HotkeyGesture value)
        {
            return NativeMethods.RegisterHotKey(Handle, id, value.NativeModifiers | NativeMethods.MOD_NOREPEAT, (uint)value.VirtualKey);
        }

        private bool Probe(HotkeyGesture value)
        {
            if (value.IsCopilotKey)
            {
                // Read through the keyboard hook rather than RegisterHotKey, so the shell's own claim does not block it.
                return true;
            }

            if (!Register(ProbeId, value))
            {
                return false;
            }

            NativeMethods.UnregisterHotKey(Handle, ProbeId);
            return true;
        }

        private void UnregisterDictation()
        {
            if (dictationViaHook)
            {
                dictationViaHook = false;
                dictationRegistered = false;
                ReleaseUnusedHook();
            }

            if (dictationRegistered)
            {
                NativeMethods.UnregisterHotKey(Handle, registeredId);
                dictationRegistered = false;
            }
        }
    }
}
