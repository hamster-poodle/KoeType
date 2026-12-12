using System;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace KoeType.Desktop
{
    internal enum RecordingMode
    {
        /// <summary>Tap to toggle, or hold while speaking and release to finish.</summary>
        TapOrHold,

        /// <summary>Every press starts or finishes.</summary>
        ToggleOnly,
    }

    internal sealed class DesktopSettings
    {
        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            Converters = { new JsonStringEnumConverter() },
        };

        public int HotkeyModifiers { get; set; } = (int)HotkeyGesture.Default.Modifiers;

        public int HotkeyKey { get; set; } = (int)HotkeyGesture.Default.Key;

        public RecordingMode Mode { get; set; } = RecordingMode.TapOrHold;

        /// <summary>Mute the audio outputs while the microphone records (not while recognising). Off unless chosen.</summary>
        public bool MuteWhileRecording { get; set; } = true;

        private string uiLanguage = Desktop.UiLanguage.SystemPreference;

        /// <summary>"system" or a display language code ("en", "ja", "ko", …). A missing or unknown value reads as "system".</summary>
        public string UiLanguage
        {
            get => uiLanguage;
            set => uiLanguage = Desktop.UiLanguage.Normalize(value);
        }

        private string speechLanguage = SpeechLanguageChoice.Auto;

        /// <summary>
        /// "auto" (each recording identifies its language) or the BCP-47 language every recording is transcribed in.
        /// Independent of the display language. A missing or malformed value reads as "auto".
        /// </summary>
        public string SpeechLanguage
        {
            get => speechLanguage;
            set => speechLanguage = SpeechLanguageChoice.Normalize(value);
        }

        [JsonIgnore]
        public HotkeyGesture Hotkey
        {
            get
            {
                HotkeyGesture value = new HotkeyGesture((Desktop.HotkeyModifiers)HotkeyModifiers, (Keys)HotkeyKey);
                return value.IsValid ? value : HotkeyGesture.Default;
            }

            set
            {
                HotkeyModifiers = (int)value.Modifiers;
                HotkeyKey = (int)value.Key;
            }
        }

        private static string FilePath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "KoeType", "desktop-settings.json");

        public static DesktopSettings Load()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    DesktopSettings? loaded = JsonSerializer.Deserialize<DesktopSettings>(File.ReadAllText(FilePath, Encoding.UTF8), JsonOptions);
                    if (loaded != null)
                    {
                        return loaded;
                    }
                }
            }
            catch (Exception ex)
            {
                DesktopLog.Error("設定の読込み", ex);
            }

            return new DesktopSettings();
        }

        [JsonIgnore]
        public bool SaveFailed { get; private set; }

        public void Save()
        {
            try
            {
                string path = FilePath;
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                string temp = path + ".tmp";
                File.WriteAllText(temp, JsonSerializer.Serialize(this, JsonOptions), new UTF8Encoding(false));
                File.Move(temp, path, true);
                SaveFailed = false;
            }
            catch (Exception ex)
            {
                SaveFailed = true;
                DesktopLog.Error("設定の保存", ex);
            }
        }
    }

    /// <summary>Error-only log. Never writes recognised text.</summary>
    internal static class DesktopLog
    {
        private static readonly object Gate = new object();

        private static string FilePath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KoeType", "logs", "desktop.log");

        public static void Error(string context, Exception? exception)
        {
            string detail = exception == null ? "(詳細なし)" : exception.GetType().FullName + ": " + exception.Message;
            Write("ERROR " + context + " " + detail);
        }

        public static void Info(string message)
        {
            Write("INFO " + message);
        }

        private static void Write(string line)
        {
            try
            {
                lock (Gate)
                {
                    string path = FilePath;
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    FileInfo info = new FileInfo(path);
                    if (info.Exists && info.Length > 512 * 1024)
                    {
                        File.Move(path, path + ".1", true);
                    }

                    File.AppendAllText(path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + line + Environment.NewLine, Encoding.UTF8);
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>Per-user single instance; a second launch asks the first one to show its window.</summary>
    internal sealed class SingleInstance : IDisposable
    {
        private const string MutexName = @"Local\KoeType.Desktop.Instance";
        private const string ShowEventName = @"Local\KoeType.Desktop.Show";

        private readonly Mutex mutex;
        private readonly EventWaitHandle showEvent;
        private RegisteredWaitHandle? registration;
        private bool ownsMutex;

        public SingleInstance()
        {
            mutex = new Mutex(true, MutexName, out bool createdNew);
            ownsMutex = createdNew;
            if (!createdNew)
            {
                try
                {
                    ownsMutex = mutex.WaitOne(0);
                }
                catch (AbandonedMutexException)
                {
                    ownsMutex = true;
                }
            }

            showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        }

        public bool IsPrimary => ownsMutex;

        public void RequestShowInPrimary()
        {
            NativeMethods.AllowSetForegroundWindow(NativeMethods.ASFW_ANY);
            showEvent.Set();
        }

        public void ListenForShowRequests(Action onShowRequested)
        {
            registration = ThreadPool.RegisterWaitForSingleObject(showEvent, (_, _) => onShowRequested(), null, Timeout.Infinite, false);
        }

        public void Dispose()
        {
            registration?.Unregister(null);
            if (ownsMutex)
            {
                try
                {
                    mutex.ReleaseMutex();
                }
                catch (ApplicationException)
                {
                }

                ownsMutex = false;
            }

            mutex.Dispose();
            showEvent.Dispose();
        }
    }

    internal enum StartupState
    {
        Off,
        On,
        OnOtherLocation,
        DisabledInTaskManager,
    }

    /// <summary>Sign-in start via HKCU Run (current user only).</summary>
    internal static class StartupRegistration
    {
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
        private const string ValueName = "KoeType";

        public static string? ExecutablePath
        {
            get
            {
                string? path = Environment.ProcessPath;
                if (path != null && string.Equals(Path.GetFileName(path), "dotnet.exe", StringComparison.OrdinalIgnoreCase))
                {
                    string candidate = Path.Combine(AppContext.BaseDirectory, "KoeType.exe");
                    path = File.Exists(candidate) ? candidate : null;
                }

                return path;
            }
        }

        private static string? Command => ExecutablePath == null ? null : "\"" + ExecutablePath + "\" --tray";

        public static StartupState GetState()
        {
            using RegistryKey? run = Registry.CurrentUser.OpenSubKey(RunKey, false);
            string? value = run?.GetValue(ValueName) as string;
            if (string.IsNullOrWhiteSpace(value))
            {
                return StartupState.Off;
            }

            using (RegistryKey? approved = Registry.CurrentUser.OpenSubKey(ApprovedKey, false))
            {
                if (approved?.GetValue(ValueName) is byte[] flags && flags.Length > 0 && (flags[0] & 1) == 1)
                {
                    return StartupState.DisabledInTaskManager;
                }
            }

            return string.Equals(value, Command, StringComparison.OrdinalIgnoreCase) ? StartupState.On : StartupState.OnOtherLocation;
        }

        public static void Enable()
        {
            string command = Command ?? throw new InvalidOperationException("実行ファイルの場所を確認できませんでした。");
            using (RegistryKey run = Registry.CurrentUser.CreateSubKey(RunKey, true))
            {
                run.SetValue(ValueName, command, RegistryValueKind.String);
            }

            // The user turned it on here explicitly, so clear an earlier "disabled" mark from Task Manager.
            using RegistryKey? approved = Registry.CurrentUser.OpenSubKey(ApprovedKey, true);
            approved?.DeleteValue(ValueName, false);
        }

        public static void Disable()
        {
            using RegistryKey? run = Registry.CurrentUser.OpenSubKey(RunKey, true);
            run?.DeleteValue(ValueName, false);
        }
    }

    internal static class ClipboardHelper
    {
        /// <summary>Only called from an explicit user action (コピー button / menu).</summary>
        public static bool TrySetText(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return false;
            }

            try
            {
                Clipboard.SetDataObject(text, true, 5, 100);
                return true;
            }
            catch (ExternalException ex)
            {
                DesktopLog.Error("クリップボード", ex);
                return false;
            }
            catch (ThreadStateException ex)
            {
                DesktopLog.Error("クリップボード", ex);
                return false;
            }
        }
    }

    internal static class UiFonts
    {
        private static string? family;

        public static string FamilyName
        {
            get
            {
                if (family != null)
                {
                    return family;
                }

                foreach (string candidate in new[] { "Yu Gothic UI", "Meiryo UI" })
                {
                    using Font probe = new Font(candidate, 9f);
                    if (string.Equals(probe.Name, candidate, StringComparison.OrdinalIgnoreCase))
                    {
                        family = candidate;
                        return family;
                    }
                }

                family = SystemFonts.MessageBoxFont?.FontFamily.Name ?? FontFamily.GenericSansSerif.Name;
                return family;
            }
        }

        /// <summary>
        /// The UI family for a display language: the Japanese UI face for Japanese and English (as before), the Windows
        /// face made for the script elsewhere, so Chinese, Korean, Thai, Indic and Arabic text is not drawn with
        /// Japanese glyphs or fallback fonts. Falls back to <see cref="FamilyName"/> when the face is not installed.
        /// </summary>
        public static string FamilyFor(string code)
        {
            string? wanted = ScriptFamily(code);
            if (wanted == null)
            {
                return FamilyName;
            }

            lock (Installed)
            {
                if (!Installed.TryGetValue(wanted, out bool present))
                {
                    using Font probe = new Font(wanted, 9f);
                    present = string.Equals(probe.Name, wanted, StringComparison.OrdinalIgnoreCase);
                    Installed[wanted] = present;
                }

                return present ? wanted : FamilyName;
            }
        }

        /// <summary>Whether page titles can use the Latin serif display face (Latin, Greek and Cyrillic scripts).</summary>
        public static bool HasLatinTitles(string code)
        {
            return code == "en" || (ScriptFamily(code) == "Segoe UI" && !LocaleCatalog.IsRightToLeft(code));
        }

        private static string? ScriptFamily(string code)
        {
            string language = code.Split('-')[0].ToLowerInvariant();
            return language switch
            {
                "ja" or "en" => null,
                "ko" => "Malgun Gothic",
                "zh" => code.Contains("Hant", StringComparison.OrdinalIgnoreCase) || code.EndsWith("-TW", StringComparison.OrdinalIgnoreCase) || code.EndsWith("-HK", StringComparison.OrdinalIgnoreCase)
                    ? "Microsoft JhengHei UI"
                    : "Microsoft YaHei UI",
                "th" => "Leelawadee UI",
                "hi" or "mr" or "ne" or "bn" or "ta" or "te" or "gu" or "kn" or "ml" or "pa" or "or" or "si" => "Nirmala UI",
                "am" or "ti" => "Ebrima",
                "km" or "lo" => "Leelawadee UI",
                "hy" or "ka" => "Sylfaen",
                _ => "Segoe UI",
            };
        }

        private static readonly System.Collections.Generic.Dictionary<string, bool> Installed = new System.Collections.Generic.Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        public static Font Create(float points, FontStyle style = FontStyle.Regular)
        {
            return new Font(FamilyName, points, style, GraphicsUnit.Point);
        }

        public static Font CreatePixels(float pixels, FontStyle style = FontStyle.Regular)
        {
            return new Font(FamilyName, pixels, style, GraphicsUnit.Pixel);
        }
    }
}
