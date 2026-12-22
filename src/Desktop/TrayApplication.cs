using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Windows.Forms;
using Hamster;
using Microsoft.Win32;

namespace KoeType.Desktop
{
    /// <summary>Notification-area app: owns the service, shortcut, overlay and settings window.</summary>
    internal sealed class TrayApplication : ApplicationContext
    {
        private readonly SynchronizationContext ui;
        private readonly DesktopSettings settings;
        private readonly TrayIconSet icons;
        private readonly RecordingIndicator indicator;
        private readonly ResultHistory history;
        private readonly HotkeyManager hotkeys;
        private readonly DictationService? service;
        private readonly DictationController controller;
        private readonly NotifyIcon tray;
        private readonly ToolStripMenuItem statusItem;
        private readonly ToolStripMenuItem stopItem;
        private readonly ToolStripMenuItem cancelItem;
        private readonly ToolStripMenuItem copyLastItem;
        private readonly ToolStripMenuItem openItem;
        private readonly UpdatesMenu updates = new(WindowsUpdates.Current);
        private readonly ToolStripMenuItem exitItem;
        private MainWindow? window;
        private InputAccessNotice? inputNotice;
        private bool copyFailed;
        private bool exiting;

        public TrayApplication(SingleInstance instance, bool showWindow, IReadOnlyList<DictationResult>? resumedHistory = null)
        {
            ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
            settings = DesktopSettings.Load();
            UiLanguage.Apply(settings.UiLanguage);
            icons = new TrayIconSet();
            indicator = new RecordingIndicator();
            history = new ResultHistory(resumedHistory);
            hotkeys = new HotkeyManager();

            string? serviceError = null;
            try
            {
                service = new DictationService();
            }
            catch (Exception ex)
            {
                DesktopLog.Error("音声認識サービスの準備", ex);
                serviceError = DictationController.DescribeError(ex, "音声認識を準備できませんでした。");
            }

            controller = new DictationController(service, serviceError, hotkeys, indicator, history, () => settings);
            hotkeys.DictationPressed += (_, _) => controller.HandleHotkey();
            hotkeys.CancelPressed += (_, _) => controller.Cancel();

            statusItem = new ToolStripMenuItem { Enabled = false };
            stopItem = new ToolStripMenuItem();
            stopItem.Click += (_, _) => controller.Stop();
            cancelItem = new ToolStripMenuItem();
            cancelItem.Click += (_, _) => controller.Cancel();
            copyLastItem = new ToolStripMenuItem();
            copyLastItem.Click += (_, _) => CopyLast();
            openItem = new ToolStripMenuItem();
            openItem.Font = new System.Drawing.Font(openItem.Font, System.Drawing.FontStyle.Bold);
            openItem.Click += (_, _) => ShowMainWindow();
            exitItem = new ToolStripMenuItem();
            exitItem.Click += (_, _) => ExitApplication();
            UpdateMenuTexts();

            ContextMenuStrip menu = new ContextMenuStrip();
            menu.Items.AddRange(new ToolStripItem[]
            {
                statusItem,
                new ToolStripSeparator(),
                stopItem,
                cancelItem,
                copyLastItem,
                new ToolStripSeparator(),
                openItem,
                updates,
                exitItem,
            });
            menu.Opening += (_, _) => UpdateMenu();
            menu.RightToLeft = UiLanguage.IsRightToLeft ? RightToLeft.Yes : RightToLeft.No;

            tray = new NotifyIcon { ContextMenuStrip = menu, Icon = icons.Idle, Text = "KoeType" };
            tray.MouseClick += (_, e) =>
            {
                if (e.Button == MouseButtons.Left)
                {
                    ShowMainWindow();
                }
            };

            controller.StateChanged += (_, _) => UpdateTray();
            controller.MicrophoneAccessDenied += OpenMicrophoneSettings;
            controller.InputBlocked += OfferCopy;
            history.Changed += (_, _) => DismissNotice();
            hotkeys.RegistrationChanged += (_, _) => UpdateTray();
            UiLanguage.Changed += OnUiLanguageChanged;
            Application.ThreadException += OnThreadException;
            SystemEvents.SessionEnding += OnSessionEnding;

            hotkeys.TrySetDictationHotkey(settings.Hotkey);
            UpdateTray();
            tray.Visible = true;
            updates.Watch(tray, ui, controller);

            instance.ListenForShowRequests(() => ui.Post(_ => ShowMainWindow(), null));

            if (showWindow)
            {
                ShowMainWindow();
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Shutdown();
            }

            base.Dispose(disposing);
        }

        private void ShowMainWindow()
        {
            if (exiting)
            {
                return;
            }

            if (window == null || window.IsDisposed)
            {
                window = new MainWindow(settings, hotkeys, history, controller, settings.Save, icons.AppIcon);
            }

            window.ShowFront();
        }

        private void CopyLast()
        {
            DictationResult? latest = history.Latest;
            if (latest == null)
            {
                return;
            }

            copyFailed = !ClipboardHelper.TrySetText(latest.Text);
            RefreshTrayText();
        }

        private void OpenMicrophoneSettings()
        {
            if (exiting) return;
            DismissNotice();
            try
            {
                Process.Start(new ProcessStartInfo("ms-settings:privacy-microphone") { UseShellExecute = true })?.Dispose();
            }
            catch (Exception ex)
            {
                DesktopLog.Error("マイクのプライバシー設定", ex);
                MessageBox.Show(UiLanguage.Message(MicrophoneAccess.Advice), "KoeType",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }

        private void OfferCopy(DictationResult result)
        {
            if (exiting) return;
            DismissNotice();
            inputNotice = new InputAccessNotice(result, ClipboardHelper.TrySetText);
            inputNotice.FormClosed += (_, _) => inputNotice = null;
            inputNotice.Show();
        }

        private void DismissNotice()
        {
            inputNotice?.Close();
        }

        private void OnUiLanguageChanged(object? sender, EventArgs e)
        {
            ui.Post(_ =>
            {
                if (exiting)
                {
                    return;
                }

                UpdateMenuTexts();
                if (tray.ContextMenuStrip != null)
                {
                    tray.ContextMenuStrip.RightToLeft = UiLanguage.IsRightToLeft ? RightToLeft.Yes : RightToLeft.No;
                }

                UpdateMenu();
                RefreshTrayText();
            }, null);
        }

        private void UpdateMenuTexts()
        {
            stopItem.Text = UiLanguage.Text("desktop.tray.stop", "録音を停止", "Stop recording");
            cancelItem.Text = UiLanguage.Text("desktop.tray.cancel", "取り消し", "Cancel");
            copyLastItem.Text = InputAccessNotice.CopyLabel;
            openItem.Text = UiLanguage.Text("desktop.tray.settings", "設定…", "Settings…");
            exitItem.Text = UiLanguage.Text("desktop.tray.exit", "終了", "Exit");
        }

        private void SetTrayText(string text)
        {
            tray.Text = text.Length > 63 ? text.Substring(0, 63) : text;
        }

        private void UpdateMenu()
        {
            DictationPhase phase = controller.Phase;
            statusItem.Text = "KoeType — " + StatusText();
            stopItem.Visible = phase == DictationPhase.Recording;
            cancelItem.Visible = phase != DictationPhase.Idle;
            string hk = (hotkeys.Gesture ?? settings.Hotkey).ToString();
            stopItem.ShortcutKeyDisplayString = hk;
            cancelItem.ShortcutKeyDisplayString = "Esc";
            copyLastItem.Enabled = history.Latest != null;
            updates.RefreshItems();
        }

        private string StatusText()
        {
            if (hotkeys.IsSuspended)
            {
                return UiLanguage.Text("desktop.tray.choosingKey", "録音キーを指定中", "Choosing a recording key");
            }

            if (!hotkeys.IsRegistered)
            {
                return UiLanguage.Text("desktop.tray.keyUnavailable", "録音キーを使えません", "Recording key unavailable");
            }

            switch (controller.Phase)
            {
                case DictationPhase.Recording: return UiLanguage.Text("desktop.tray.recording", "録音中", "Recording");
                case DictationPhase.Transcribing: return UiLanguage.Text("desktop.tray.transcribing", "文字にしています", "Transcribing");
                case DictationPhase.Inserting: return UiLanguage.Text("desktop.tray.typing", "入力中", "Typing");
                default: return UiLanguage.Text("desktop.tray.ready", "待機中", "Ready");
            }
        }

        private void UpdateTray()
        {
            if (exiting)
            {
                return;
            }

            DictationPhase phase = controller.Phase;
            if (phase != DictationPhase.Idle) DismissNotice();
            tray.Icon = phase == DictationPhase.Recording
                ? icons.Recording
                : hotkeys.IsRegistered || hotkeys.IsSuspended ? icons.Idle : icons.Warning;

            copyFailed = false;
            RefreshTrayText();
        }

        private void RefreshTrayText()
        {
            if (copyFailed)
            {
                SetTrayText(UiLanguage.Text("desktop.tray.copyFailed", "KoeType — コピーできませんでした", "KoeType — Couldn't copy"));
                return;
            }

            string hk = (hotkeys.Gesture ?? settings.Hotkey).ToString();
            string tip = controller.Phase == DictationPhase.Idle && hotkeys.IsRegistered
                ? UiLanguage.Text("desktop.tray.dictateWith", "KoeType — {key} で音声入力", "KoeType — Dictate with {key}").Replace("{key}", hk, StringComparison.Ordinal)
                : "KoeType — " + StatusText();
            SetTrayText(tip);
        }

        private void OnThreadException(object? sender, ThreadExceptionEventArgs e)
        {
            DesktopLog.Error("画面処理", e.Exception);
        }

        private void OnSessionEnding(object? sender, SessionEndingEventArgs e)
        {
            ui.Post(_ => controller.Cancel(), null);
        }

        private void ExitApplication()
        {
            if (exiting)
            {
                return;
            }

            Shutdown();
            ExitThread();
        }

        private void Shutdown()
        {
            if (exiting)
            {
                return;
            }

            exiting = true;
            DismissNotice();
            UiLanguage.Changed -= OnUiLanguageChanged;
            SystemEvents.SessionEnding -= OnSessionEnding;
            Application.ThreadException -= OnThreadException;

            controller.Dispose();
            hotkeys.Dispose();
            tray.Visible = false;
            tray.ContextMenuStrip?.Dispose();
            tray.Dispose();
            indicator.Dispose();
            if (window != null && !window.IsDisposed)
            {
                window.CloseForExit();
                window.Dispose();
            }

            try
            {
                service?.Dispose();
            }
            catch (Exception ex)
            {
                DesktopLog.Error("音声認識サービスの終了", ex);
            }

            icons.Dispose();
        }
    }
}
