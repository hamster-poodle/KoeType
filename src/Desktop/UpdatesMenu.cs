using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Hamster;

namespace KoeType.Desktop;

internal sealed class UpdatesMenu : ToolStripMenuItem
{
    readonly WindowsUpdates updates;
    readonly ToolStripMenuItem autoCheck = new();
    readonly ToolStripMenuItem checkNow = new();
    readonly ToolStripMenuItem releasePage = new();
    readonly CancellationTokenSource stop = new();
    UpdateInfo? available;
    UpdateInfo? announced;

    public UpdatesMenu(WindowsUpdates updates)
    {
        this.updates = updates;
        DropDownItems.AddRange(new ToolStripItem[] { releasePage, checkNow, autoCheck });
        autoCheck.Click += (_, _) =>
        {
            if (!updates.SetAutomatic(!autoCheck.Checked))
                MessageBox.Show(MainWindowText.Current.SettingsSaveFailed, "KoeType");
        };
        releasePage.Click += (_, _) => OpenRelease(available);
        Disposed += (_, _) => { stop.Cancel(); stop.Dispose(); };
    }

    public void Watch(NotifyIcon tray, SynchronizationContext ui, DictationController controller)
    {
        void Announce(UpdateInfo? info, string message)
        {
            announced = info;
            tray.ShowBalloonTip(15000, info == null ? "KoeType" :
                UiLanguage.Text("desktop.updates.available", "新版があります", "Update available"),
                message, ToolTipIcon.Info);
        }

        tray.BalloonTipClicked += (_, _) => OpenRelease(announced);
        _ = updates.WatchAsync(info =>
        {
            var sent = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            ui.Post(_ =>
            {
                try
                {
                    if (IsDisposed || !updates.Automatic) return;
                    Announce(info, info.Label(UiLanguage.IsJapanese) + "\n" + UiLanguage.Text("desktop.updates.open", "配布ページを開く", "Open release page"));
                    sent.TrySetResult(true);
                }
                finally { sent.TrySetResult(false); }
            }, null);
            return sent.Task;
        }, stop.Token);

        checkNow.Click += async (_, _) =>
        {
            checkNow.Enabled = false;
            bool success = await updates.CheckAsync();
            if (IsDisposed) return;
            checkNow.Enabled = true;
            RefreshItems();
            var result = success ? available : null;
            string message = !success ? UiLanguage.Text("desktop.updates.failed", "更新を確認できませんでした。", "Couldn't check for updates.")
                : result == null ? UiLanguage.Text("desktop.updates.current", "最新のバージョンです。", "You're up to date.")
                : result.Label(UiLanguage.IsJapanese) + "\n" + UiLanguage.Text("desktop.updates.prompt", "配布ページを開きますか？", "Open the release page?");
            // Recording can start while a manual request is in flight. A dialog would change its target.
            if (controller.Phase != DictationPhase.Idle || controller.CanReconvert) Announce(result, message);
            else if (result == null) MessageBox.Show(message, "KoeType");
            else if (MessageBox.Show(message, "KoeType", MessageBoxButtons.YesNo) == DialogResult.Yes) OpenRelease(result);
        };
    }

    public void RefreshItems()
    {
        available = updates.Available;
        Text = UiLanguage.Text("desktop.updates.title", "更新", "Updates") + (available == null ? "" : " · " + available.Label(UiLanguage.IsJapanese));
        autoCheck.Checked = updates.Automatic;
        autoCheck.Text = UiLanguage.Text("desktop.updates.auto", "更新を自動で確認", "Check for updates automatically");
        checkNow.Text = UiLanguage.Text("desktop.updates.check", "更新を確認", "Check for updates");
        releasePage.Text = UiLanguage.Text("desktop.updates.open", "配布ページを開く", "Open release page");
        releasePage.Visible = available != null;
    }

    static void OpenRelease(UpdateInfo? info)
    {
        if (info != null && !info.Open())
            MessageBox.Show(UiLanguage.Text("desktop.updates.openFailed", "配布ページを開けませんでした。", "Couldn't open the release page."), "KoeType");
    }
}
