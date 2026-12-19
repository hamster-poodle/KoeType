using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using KoeType.Desktop;
using Hamster.Spelling;

// Mouse wheel over History: the read-only result texts must pass the wheel on to the list (and the list to the page)
// whenever they have nothing left to scroll in that direction. Real WM_MOUSEWHEEL messages, an off-screen window,
// in-memory results and a temporary dictionary; no settings, dictionary or input device of the user is touched.
internal static class HistoryWheelTests
{
    private const int WM_MOUSEWHEEL = 0x020A, MK_CONTROL = 0x0008, EM_GETSCROLLPOS = 0x04DD;
    private static int failures;

    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, ref Point lParam);
    [DllImport("user32.dll")] private static extern IntPtr GetFocus();

    private static void Expect(bool ok, string what)
    {
        Console.WriteLine((ok ? "PASS " : "FAIL ") + what);
        if (!ok) failures++;
    }

    private static void Pump()
    {
        // RichEdit animates its own wheel scrolling on a timer.
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (clock.ElapsedMilliseconds < 120) { Application.DoEvents(); Thread.Sleep(5); }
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
        string path = Path.Combine(Path.GetTempPath(), "koetype-wheel-" + Guid.NewGuid() + ".json");
        try
        {
            using var controller = new DictationController(null, null, keys, indicator, history, () => settings, new CorrectionDictionary(path));
            for (int i = 0; i < 12; i++)
                history.Add(new DictationResult($"短い結果 {i}", DateTime.Today.AddHours(10).AddMinutes(i), ResultStatus.Inserted, null));
            history.Add(new DictationResult(string.Join("\n", Enumerable.Range(1, 40).Select(i => $"長い行 {i} の文字起こし")),
                DateTime.Today.AddHours(11), ResultStatus.Inserted, null));

            using var window = new MainWindow(settings, keys, history, controller, () => { }, SystemIcons.Application);
            window.StartPosition = FormStartPosition.Manual;
            window.Location = new Point(-30000, -30000);
            window.Size = new Size(900, 700);
            window.Show();
            Application.DoEvents();
            Control Find(string name) => window.Controls.Find(name, true)[0];
            ((Button)Find("navHistory")).PerformClick();
            Application.DoEvents();

            var list = (ScrollableControl)Find("historyList");
            var page = (ScrollableControl)Find("historyPage");
            page.AutoScrollMinSize = new Size(0, page.ClientSize.Height + 200);
            var texts = window.Controls.Find("historyText", true).Cast<RichTextBox>().ToArray();
            RichTextBox Short(int n) => texts.First(t => t.Text == $"短い結果 {n}");
            RichTextBox longText = texts.First(t => t.Text.StartsWith("長い行", StringComparison.Ordinal));
            Expect(list.VerticalScroll.Visible && page.VerticalScroll.Visible, "list and page both overflow");

            void Wheel(Control target, int delta, int keyState = 0)
            {
                Point p = target.PointToScreen(new Point(5, 5));
                SendMessage(target.Handle, WM_MOUSEWHEEL, (IntPtr)((delta << 16) | keyState), (IntPtr)((p.Y << 16) | (p.X & 0xFFFF)));
                Pump();
            }
            int ListPos() => -list.AutoScrollPosition.Y;
            int PagePos() => -page.AutoScrollPosition.Y;
            int TextPos(RichTextBox t) { var pt = Point.Empty; SendMessage(t.Handle, EM_GETSCROLLPOS, IntPtr.Zero, ref pt); return pt.Y; }
            void Place(int listPos, int pagePos)
            {
                list.AutoScrollPosition = new Point(0, listPos);
                page.AutoScrollPosition = new Point(0, pagePos);
                Application.DoEvents();
            }
            int ListMax() => list.DisplayRectangle.Height - list.ClientSize.Height;

            int lines = SystemInformation.MouseWheelScrollLines;
            int notch = lines < 0 ? list.ClientSize.Height : (int)Math.Min(list.ClientSize.Height, (long)lines * list.Font.Height);
            var row = Short(3).Parent!;
            foreach (var (name, target) in new (string, Control)[] { ("text", Short(3)), ("time", row.Controls.Find("historyTime", false)[0]), ("padding", row) })
            {
                Place(0, 0);
                Wheel(target, -120);
                Expect(ListPos() == notch && PagePos() == 0, $"one notch over a short row's {name} moves the list by the system lines ({ListPos()} of {notch})");
            }
            Wheel(Short(3), 120);
            Expect(ListPos() == 0, "and back up");

            if (lines == 0)
            {
                Place(ListMax(), 0);
                Wheel(Short(0), -120);
                Expect(ListPos() == ListMax() && PagePos() == 0, "disabled wheel does not scroll at the boundary either");
                return failures == 0 ? 0 : 1;
            }

            Place(0, 0);
            for (int i = 0; i < 4; i++) Wheel(Short(3), -30);
            Expect(ListPos() == notch, $"four quarter notches add up to one notch ({ListPos()})");

            Short(5).Focus();
            Short(5).Select(1, 2);
            Place(0, 0);
            Wheel(Short(7), -120);
            Wheel(Short(5), -120);
            Expect(ListPos() == Math.Min(ListMax(), notch * 2), $"focused and unfocused rows both scroll the list ({ListPos()})");
            Expect(GetFocus() == Short(5).Handle && Short(5).SelectionStart == 1 && Short(5).SelectionLength == 2, "focus and selection unchanged");

            Place(0, 0);
            Wheel(longText, -120);
            Expect(TextPos(longText) > 0 && ListPos() == 0, "a long result scrolls its own text first");
            int end = -1;
            for (int i = 0; i < 80 && TextPos(longText) != end; i++) { end = TextPos(longText); Wheel(longText, -120); }
            Place(0, 0);
            Wheel(longText, -120);
            Expect(TextPos(longText) == end && ListPos() == notch, $"at the end of its text the next notch moves only the list ({ListPos()})");
            Wheel(longText, 120);
            Expect(TextPos(longText) < end && ListPos() == notch, "wheel up scrolls the text back before the list");

            Place(ListMax(), 0);
            Wheel(Short(0), -120);
            Expect(ListPos() == ListMax() && PagePos() > 0, $"at the list's end the page scrolls ({PagePos()})");
            Place(ListMax() - 10, 0);
            Wheel(Short(0), -120);
            Expect(ListPos() == ListMax() && PagePos() == 0, "a notch that reaches the list's end does not also move the page");
            Place(0, 60);
            Wheel(Short(3), 120);
            Expect(ListPos() == 0 && PagePos() < 60, "at the list's top wheel up scrolls the page");

            Place(0, 0);
            Wheel(Short(3), -120, MK_CONTROL);
            Expect(ListPos() == 0 && PagePos() == 0, "Ctrl+wheel stays with the text (zoom), no scrolling");
        }
        finally
        {
            File.Delete(path);
        }

        Console.WriteLine(failures == 0 ? "ALL PASS" : $"{failures} FAILED");
        return failures == 0 ? 0 : 1;
    }
}
