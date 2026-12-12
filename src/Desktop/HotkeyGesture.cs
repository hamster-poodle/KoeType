using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace KoeType.Desktop
{
    [Flags]
    internal enum HotkeyModifiers
    {
        None = 0,
        Alt = 1,
        Control = 2,
        Shift = 4,
        Win = 8,
    }

    internal readonly struct HotkeyGesture : IEquatable<HotkeyGesture>
    {
        public HotkeyGesture(HotkeyModifiers modifiers, Keys key)
        {
            Modifiers = modifiers & (HotkeyModifiers.Alt | HotkeyModifiers.Control | HotkeyModifiers.Shift | HotkeyModifiers.Win);
            Key = key & Keys.KeyCode;
        }

        public HotkeyModifiers Modifiers { get; }

        public Keys Key { get; }

        /// <summary>The standard Copilot key, which keyboards send as Win+Shift+F23.</summary>
        public static HotkeyGesture CopilotKey => new HotkeyGesture(HotkeyModifiers.Win | HotkeyModifiers.Shift, Keys.F23);

        /// <summary>The shortcut used before the Copilot key became the default.</summary>
        public static HotkeyGesture Classic => new HotkeyGesture(HotkeyModifiers.Control | HotkeyModifiers.Alt, Keys.Space);

        public static HotkeyGesture Default => CopilotKey;

        /// <summary>Choices offered when the default is taken by another app.</summary>
        public static IReadOnlyList<HotkeyGesture> Presets { get; } = new[]
        {
            CopilotKey,
            Classic,
            new HotkeyGesture(HotkeyModifiers.None, Keys.F9),
            new HotkeyGesture(HotkeyModifiers.Control | HotkeyModifiers.Shift, Keys.Space),
            new HotkeyGesture(HotkeyModifiers.Control | HotkeyModifiers.Alt | HotkeyModifiers.Shift, Keys.Space),
            new HotkeyGesture(HotkeyModifiers.Control | HotkeyModifiers.Alt, Keys.K),
            new HotkeyGesture(HotkeyModifiers.Control | HotkeyModifiers.Alt, Keys.F9),
            new HotkeyGesture(HotkeyModifiers.Control, Keys.F12),
        };

        public bool IsValid
        {
            get
            {
                if (Key == Keys.None || Key == Keys.Escape || IsModifierKey(Key) || IsNonKey(Key))
                {
                    return false;
                }

                // A function key can stand on its own. Letters, digits and editing keys
                // need a shortcut modifier so ordinary typing keeps working in other apps.
                return (Key >= Keys.F1 && Key <= Keys.F24) ||
                    (Modifiers & (HotkeyModifiers.Control | HotkeyModifiers.Alt | HotkeyModifiers.Win)) != 0;
            }
        }

        public uint NativeModifiers
        {
            get
            {
                uint value = 0;
                if ((Modifiers & HotkeyModifiers.Alt) != 0)
                {
                    value |= NativeMethods.MOD_ALT;
                }

                if ((Modifiers & HotkeyModifiers.Control) != 0)
                {
                    value |= NativeMethods.MOD_CONTROL;
                }

                if ((Modifiers & HotkeyModifiers.Shift) != 0)
                {
                    value |= NativeMethods.MOD_SHIFT;
                }

                if ((Modifiers & HotkeyModifiers.Win) != 0)
                {
                    value |= NativeMethods.MOD_WIN;
                }

                return value;
            }
        }

        public int VirtualKey => (int)Key;

        public bool IsCopilotKey => Modifiers == (HotkeyModifiers.Win | HotkeyModifiers.Shift) && Key == Keys.F23;

        public static bool IsModifierKey(Keys key)
        {
            switch (key & Keys.KeyCode)
            {
                case Keys.ShiftKey:
                case Keys.LShiftKey:
                case Keys.RShiftKey:
                case Keys.ControlKey:
                case Keys.LControlKey:
                case Keys.RControlKey:
                case Keys.Menu:
                case Keys.LMenu:
                case Keys.RMenu:
                case Keys.LWin:
                case Keys.RWin:
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>
        /// Codes that are not a key the user can press: mouse buttons, reserved and unassigned codes, and the
        /// stand-ins that Windows, IMEs and other tools send (IME processing, Unicode packets,
        /// menu masks). They can arrive while modifiers are held, but must never become the shortcut.
        /// </summary>
        public static bool IsNonKey(Keys key)
        {
            int vk = (int)(key & Keys.KeyCode);
            switch (vk)
            {
                case 0x01: // mouse buttons (0x03 is Ctrl+Break, a real key)
                case 0x02:
                case 0x04:
                case 0x05:
                case 0x06:
                case 0x07: // reserved; can be injected as a menu mask
                case 0x0A:
                case 0x0B:
                case 0x0E:
                case 0x0F:
                case 0x5E:
                case 0xE0:
                case 0xE5: // VK_PROCESSKEY: the IME took the real key
                case 0xE7: // VK_PACKET: injected Unicode text
                case 0xE8: // unassigned; a common menu mask
                case 0xFC: // VK_NONAME
                case 0xFF: // no mapping; KoeType's own menu mask
                    return true;
            }

            return vk > 0xFF ||
                (vk >= 0x3A && vk <= 0x40) ||
                (vk >= 0x88 && vk <= 0x8F) ||
                (vk >= 0x97 && vk <= 0x9F) ||
                (vk >= 0xB8 && vk <= 0xB9) ||
                (vk >= 0xC3 && vk <= 0xDA); // gamepad
        }

        public static string FormatModifiers(HotkeyModifiers modifiers)
        {
            StringBuilder builder = new StringBuilder();
            if ((modifiers & HotkeyModifiers.Control) != 0)
            {
                builder.Append("Ctrl+");
            }

            if ((modifiers & HotkeyModifiers.Alt) != 0)
            {
                builder.Append("Alt+");
            }

            if ((modifiers & HotkeyModifiers.Shift) != 0)
            {
                builder.Append("Shift+");
            }

            if ((modifiers & HotkeyModifiers.Win) != 0)
            {
                builder.Append("Win+");
            }

            return builder.ToString();
        }

        public static string FormatKey(Keys key)
        {
            key &= Keys.KeyCode;
            if (key >= Keys.D0 && key <= Keys.D9)
            {
                return ((char)('0' + (key - Keys.D0))).ToString();
            }

            if (key >= Keys.NumPad0 && key <= Keys.NumPad9)
            {
                return "Num" + (key - Keys.NumPad0);
            }

            if (IsOemKey(key) && LayoutCharacter(key) is string printed)
            {
                return printed;
            }

            switch (key)
            {
                case Keys.Space: return "Space";
                case Keys.Return: return "Enter";
                case Keys.Back: return "Backspace";
                case Keys.Prior: return "PageUp";
                case Keys.Next: return "PageDown";
                case Keys.Snapshot: return "PrintScreen";
                case Keys.Capital: return "CapsLock";
                case Keys.Scroll: return "ScrollLock";
                case Keys.Apps: return "Menu";
                case Keys.Multiply: return "Num*";
                case Keys.Add: return "Num+";
                case Keys.Subtract: return "Num-";
                case Keys.Decimal: return "Num.";
                case Keys.Divide: return "Num/";
                case Keys.IMEConvert: return UiLanguage.Text("desktop.key.convert", "変換", "Convert");
                case Keys.IMENonconvert: return UiLanguage.Text("desktop.key.nonConvert", "無変換", "NonConvert");
                case Keys.KanaMode: return UiLanguage.Text("desktop.key.kana", "カタカナひらがな", "Kana");
                case Keys.KanjiMode: return UiLanguage.Text("desktop.key.kanji", "漢字", "Kanji");

                // Only when the layout cannot be read: US key caps.
                case Keys.OemSemicolon: return ";";
                case Keys.Oemplus: return "=";
                case Keys.Oemcomma: return ",";
                case Keys.OemMinus: return "-";
                case Keys.OemPeriod: return ".";
                case Keys.OemQuestion: return "/";
                case Keys.Oemtilde: return "`";
                case Keys.OemOpenBrackets: return "[";
                case Keys.OemPipe: return "\\";
                case Keys.OemCloseBrackets: return "]";
                case Keys.OemQuotes: return "'";
                case Keys.OemBackslash: return "\\";
                default: return key.ToString();
            }
        }

        public override string ToString()
        {
            return IsCopilotKey ? UiLanguage.Text("copilotKey", "Copilot キー", "Copilot key") : FormatModifiers(Modifiers) + FormatKey(Key);
        }

        /// <summary>Punctuation keys whose printed character depends on the keyboard layout (US, JIS, …).</summary>
        private static bool IsOemKey(Keys key)
        {
            int vk = (int)key;
            return (vk >= 0xBA && vk <= 0xC0) || (vk >= 0xDB && vk <= 0xDF) || vk == 0xE2;
        }

        /// <summary>The unshifted character the user's current keyboard layout prints on that key, or null.</summary>
        private static string? LayoutCharacter(Keys key)
        {
            try
            {
                uint mapped = MapVirtualKeyEx((uint)key, MAPVK_VK_TO_CHAR, GetKeyboardLayout(0));
                char c = (char)(mapped & 0xFFFF);
                if (c == '\0' || char.IsControl(c) || char.IsWhiteSpace(c))
                {
                    return null;
                }

                return char.ToUpperInvariant(c).ToString();
            }
            catch (EntryPointNotFoundException)
            {
                return null;
            }
        }

        private const uint MAPVK_VK_TO_CHAR = 2;

        [DllImport("user32.dll", EntryPoint = "MapVirtualKeyExW")]
        private static extern uint MapVirtualKeyEx(uint code, uint mapType, IntPtr layout);

        [DllImport("user32.dll")]
        private static extern IntPtr GetKeyboardLayout(uint threadId);

        public bool Equals(HotkeyGesture other)
        {
            return Modifiers == other.Modifiers && Key == other.Key;
        }

        public override bool Equals(object? obj)
        {
            return obj is HotkeyGesture other && Equals(other);
        }

        public override int GetHashCode()
        {
            return ((int)Modifiers << 16) ^ (int)Key;
        }

        public static bool operator ==(HotkeyGesture left, HotkeyGesture right) => left.Equals(right);

        public static bool operator !=(HotkeyGesture left, HotkeyGesture right) => !left.Equals(right);
    }
}
