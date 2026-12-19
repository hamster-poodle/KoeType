using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using KoeType.Desktop;
using Hamster.Spelling;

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

            void Command(Keys key)
            {
                var method = typeof(MainWindow).GetMethod("ProcessCmdKey",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
                Expect((bool)method.Invoke(window, new object[] { new Message(), key })!, $"handled {key}");
                Application.DoEvents();
            }
            Command(Keys.Control | Keys.F);
            var search = (TextBox)window.Controls.Find("historySearch", true).Single();
            search.Text = "の結果";
            Expect(search.Visible && cohere.Visible && whisper.Visible && !none.Visible, "filter Japanese history");
            Expect(!window.Controls.Find("clearButton", true).Single().Visible, "no full clear during filtering");
            Command(Keys.Down);
            Command(Keys.Enter);
            Expect(Part(whisper, "historyText").Focused, "Enter focuses the next matching result");
            Command(Keys.Control | Keys.F);
            search.Text = "kOe";
            Expect(!window.Controls.Find("copyButton", true).Single().Visible, "no stale copy on zero matches");
            history.Add(new DictationResult("KoeType"));
            Expect(RowOf("KoeType").Visible && !cohere.Visible, "new results respect case-insensitive search");
            Command(Keys.Escape);
            Expect(!search.Visible && search.Text == "" && none.Visible && cohere.Visible && whisper.Visible, "Esc restores history");
        }
        finally
        {
            File.Delete(path);
        }

        Console.WriteLine(failures == 0 ? "ALL PASS" : $"{failures} FAILED");
        return failures == 0 ? 0 : 1;
    }
}
