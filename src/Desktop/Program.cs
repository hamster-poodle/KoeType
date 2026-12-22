using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using KoeType.Desktop;

namespace KoeType
{
    internal static class Program
    {
        private const int MaxResumeChars = 16 * 1024 * 1024;

        /// <summary>
        /// KoeType.exe        : start (or bring the running one forward) and open the main window.
        /// KoeType.exe --tray : start in the notification area without opening a window (sign-in start).
        /// KoeType.exe --resume-history : updater only. Like --tray, with the previous in-memory results read from
        ///   redirected stdin (see <see cref="ResultHistory.TryParseResume"/>). Exits nonzero without starting if
        ///   another instance is running (2) or the input is missing or invalid (3).
        /// </summary>
        [STAThread]
        private static int Main(string[] args)
        {
            bool trayOnly = false;
            bool resume = false;
            foreach (string arg in args)
            {
                if (string.Equals(arg, "--tray", StringComparison.OrdinalIgnoreCase) || string.Equals(arg, "/tray", StringComparison.OrdinalIgnoreCase))
                {
                    trayOnly = true;
                }
                else if (string.Equals(arg, "--resume-history", StringComparison.OrdinalIgnoreCase))
                {
                    resume = true;
                    trayOnly = true;
                }
            }

            using SingleInstance instance = new SingleInstance();
            if (!instance.IsPrimary)
            {
                if (resume)
                {
                    DesktopLog.Info("更新後の履歴引き継ぎ: 既に起動中のため中止");
                    return 2;
                }

                if (!trayOnly)
                {
                    instance.RequestShowInPrimary();
                }

                return 0;
            }

            List<DictationResult>? resumed = null;
            if (resume)
            {
                string? failure = ReadResume(out resumed);
                if (failure != null)
                {
                    DesktopLog.Info("更新後の履歴引き継ぎ: 中止 (" + failure + ")");
                    return 3;
                }

                DesktopLog.Info("更新後の履歴引き継ぎ: " + resumed!.Count + "件");
            }

            EnsureRecognitionPriority();
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            AppDomain.CurrentDomain.UnhandledException += (_, e) => DesktopLog.Error("未処理の例外", e.ExceptionObject as Exception);
            TaskScheduler.UnobservedTaskException += (_, e) =>
            {
                DesktopLog.Error("未観測のタスク例外", e.Exception);
                e.SetObserved();
            };

            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
            using (TrayApplication app = new TrayApplication(instance, !trayOnly, resumed))
            {
                Application.Run(app);
            }

            return 0;
        }

        // CPU recognition synchronizes multiple workers. A delayed worker stalls the whole decode.
        internal static void EnsureRecognitionPriority()
        {
            try
            {
                using var process = System.Diagnostics.Process.GetCurrentProcess();
                if (process.PriorityClass is System.Diagnostics.ProcessPriorityClass.Normal or System.Diagnostics.ProcessPriorityClass.BelowNormal)
                    process.PriorityClass = System.Diagnostics.ProcessPriorityClass.AboveNormal;
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                DesktopLog.Error("音声入力の優先度設定", ex);
            }
        }

        /// <summary>Reads the update hand-over from redirected stdin only. Returns a text-free failure reason, or null.</summary>
        private static string? ReadResume(out List<DictationResult>? resumed)
        {
            resumed = null;
            if (!Console.IsInputRedirected)
            {
                return "stdin is not redirected";
            }

            Task<string> read = Task.Run(() =>
            {
                using Stream input = Console.OpenStandardInput();
                using StreamReader reader = new StreamReader(input, new UTF8Encoding(true, true), detectEncodingFromByteOrderMarks: false);
                char[] buffer = new char[8192];
                StringBuilder text = new StringBuilder();
                int count;
                while ((count = reader.Read(buffer, 0, buffer.Length)) > 0)
                {
                    text.Append(buffer, 0, count);
                    if (text.Length > MaxResumeChars)
                    {
                        throw new InvalidDataException();
                    }
                }

                return text.ToString();
            });

            string json;
            try
            {
                if (!read.Wait(TimeSpan.FromSeconds(30)))
                {
                    return "stdin timed out";
                }

                json = read.Result;
            }
            catch (AggregateException ex)
            {
                return "stdin unreadable (" + ex.InnerException?.GetType().Name + ")";
            }

            if (!ResultHistory.TryParseResume(json, out List<DictationResult> parsed, out string failure))
            {
                return failure;
            }

            resumed = parsed;
            return null;
        }
    }
}
