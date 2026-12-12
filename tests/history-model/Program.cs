using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using KoeType.Desktop;

// Old and new results use the same compact layout without showing engine metadata.
// Off-screen window, in-memory results and a temporary dictionary; no settings or input device is touched.
internal static class HistoryModelTests
{
    private static int failures;

    private static void Expect(bool ok, string what)
    {
        Console.WriteLine((ok ? "PASS " : "FAIL ") + what);
        if (!ok) failures++;
    }

    [STAThread]
    private static int Main()
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        UiLanguage.Apply("ja");
        var settings = new DesktopSettings();
        var history = new ResultHistory();
        using var keys = new HotkeyManager();
        using var indicator = new RecordingIndicator();
        string path = Path.Combine(Path.GetTempPath(), "koetype-model-" + Guid.NewGuid() + ".json");
        try
        {
            using var controller = new DictationController(null, null, keys, indicator, history, () => settings, new CorrectionDictionary(path));
            history.Add(new DictationResult("モデルのない結果", DateTime.Today.AddHours(10).AddMinutes(2), ResultStatus.NotInserted, "理由", null));
            history.Add(new DictationResult("ウィスパーの結果", DateTime.Today.AddHours(10).AddMinutes(1), ResultStatus.Inserted, null, "whisper"));
            history.Add(new DictationResult("コハイルートの結果", DateTime.Today.AddHours(10), ResultStatus.Inserted, null, "cohere"));

            using var window = new MainWindow(settings, keys, history, controller, () => { }, SystemIcons.Application);
            window.StartPosition = FormStartPosition.Manual;
            window.Location = new Point(-30000, -30000);
            window.Size = new Size(900, 700);
            window.Show();
            Application.DoEvents();
            ((Button)window.Controls.Find("navHistory", true)[0]).PerformClick();
            Application.DoEvents();

            Control RowOf(string text) => window.Controls.Find("historyText", true)
                .Cast<RichTextBox>().First(t => t.Text == text).Parent!;
            Control Part(Control row, string name) => row.Controls.Find(name, false).First();
            int BodyLeft(Control row) => ((RichTextBox)Part(row, "historyText")).Left;

            Control cohere = RowOf("コハイルートの結果");
            Control whisper = RowOf("ウィスパーの結果");
            Control none = RowOf("モデルのない結果");

            Expect(window.Controls.Find("historyModel", true).Length == 0, "no model column for current or legacy results");

            int ms = BodyLeft(cohere);
            int mw = BodyLeft(whisper);
            int mn = BodyLeft(none);
            Expect(ms == mw && mw == mn, $"every transcript starts at the same x ({ms}, {mw}, {mn})");

            int gap = BodyLeft(cohere) - Part(cohere, "historyTime").Right;
            Expect(gap >= 0 && gap <= window.LogicalToDeviceUnits(16), $"no empty model column after time ({gap}px)");
        }
        finally
        {
            File.Delete(path);
        }

        Console.WriteLine(failures == 0 ? "ALL PASS" : $"{failures} FAILED");
        return failures == 0 ? 0 : 1;
    }
}
