using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using KoeType.Desktop;
using Hamster.Spelling;

// History and Words to review in the real window, off screen: the actions sit right under the results, groups show as
// rows of spelling tags, one inline editor opens in place with a field per spelling, and corrections from History
// feed the groups. Keys go through the same pre-processing as typing. Every dictionary is a temporary file; the user's
// dictionary, settings and input devices are not touched. "unaware" runs the same checks at 96 DPI.
internal static class WordsReviewTests
{
    private static int failures;
    private static readonly string Folder = Path.Combine(Path.GetTempPath(), "koetype-words-" + Guid.NewGuid().ToString("N"));

    private static void Expect(bool ok, string what)
    {
        Console.WriteLine((ok ? "PASS " : "FAIL ") + what);
        if (!ok) failures++;
    }

    [STAThread]
    private static int Main(string[] args)
    {
        bool unaware = args.Contains("unaware");
        Application.SetHighDpiMode(unaware ? HighDpiMode.DpiUnaware : HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        Directory.CreateDirectory(Folder);
        try
        {
            UiLanguage.Apply("ja");
            Japanese();
            UiLanguage.Apply("en");
            English();
        }
        finally
        {
            Directory.Delete(Folder, true);
        }
        Console.WriteLine(failures == 0 ? "ALL PASS" : $"{failures} FAILED");
        return failures == 0 ? 0 : 1;
    }

    private sealed class Rig : IDisposable
    {
        private readonly HotkeyManager keys = new HotkeyManager();
        private readonly RecordingIndicator indicator = new RecordingIndicator();
        public readonly ResultHistory History = new ResultHistory();
        public readonly CorrectionDictionary Dictionary;
        public readonly DictationController Controller;
        public readonly MainWindow Window;
        public readonly string Path;

        public Rig(int width, params string[][] groups)
        {
            Path = System.IO.Path.Combine(Folder, Guid.NewGuid().ToString("N") + ".json");
            Dictionary = new CorrectionDictionary(Path);
            foreach (string[] group in groups) Dictionary.TrySaveGroup(null, group);
            var settings = new DesktopSettings();
            Controller = new DictationController(null, null, keys, indicator, History, () => settings, Dictionary);
            Window = new MainWindow(settings, keys, History, Controller, () => { }, SystemIcons.Application)
            {
                StartPosition = FormStartPosition.Manual, Location = new Point(-30000, -30000),
            };
            Window.Size = new Size(Scale(width), Scale(1000));
            Window.Show();
            Pump();
            Click(Find("navHistory"));
        }

        public int Scale(int logical) => (int)Math.Round(logical * (Window?.DeviceDpi ?? 96) / 96f);

        public Control Find(string name) => Window.Controls.Find(name, true).First();

        public Control[] All(string name) => Window.Controls.Find(name, true).Where(c => c.Visible).ToArray();

        public Rectangle Bounds(Control c) => new Rectangle(Window.PointToClient(c.PointToScreen(Point.Empty)), c.Size);

        public static IReadOnlyList<string> Terms(Control row) => (IReadOnlyList<string>)row.GetType().GetProperty("Terms")!.GetValue(row)!;

        public string[] Rows() => All("dictionaryGroup").OrderBy(c => Bounds(c).Top).Select(c => string.Join(" / ", Terms(c))).ToArray();

        public Control? Editor => All("groupEditor").FirstOrDefault();

        public TextBox[] Fields() => All("groupTerm").Cast<TextBox>().OrderBy(t => Bounds(t).Top).ThenBy(t => Bounds(t).Left).ToArray();

        public Control Row(string firstTerm) => All("dictionaryGroup").First(c => Terms(c)[0] == firstTerm);

        public Control? Focused()
        {
            IntPtr focus = GetFocus();
            return focus == IntPtr.Zero ? null : Control.FromHandle(focus);
        }

        public void Dispose()
        {
            Window.Close();
            Window.Dispose();
            Controller.Dispose();
            indicator.Dispose();
            keys.Dispose();
        }
    }

    private static void Pump()
    {
        for (int i = 0; i < 6; i++) Application.DoEvents();
    }

    private static void Click(Control c)
    {
        if (c is Button b) b.PerformClick();
        else c.GetType().GetMethod("OnClick", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(c, new object[] { EventArgs.Empty });
        Pump();
    }

    private const int WM_KEYDOWN = 0x0100;

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr GetFocus();

    /// <summary>A key press as the message loop hands it over: dialog keys first, then the control.</summary>
    private static void Key(Control c, Keys key)
    {
        var msg = Message.Create(c.Handle, WM_KEYDOWN, (IntPtr)key, IntPtr.Zero);
        if (c.PreProcessControlMessage(ref msg) != PreProcessControlState.MessageProcessed)
            SendMessage(c.Handle, WM_KEYDOWN, (IntPtr)key, IntPtr.Zero);
        Pump();
    }

    private static void Type(TextBox box, string text)
    {
        box.Focus();
        box.Text = text;
        Pump();
    }

    private static void Japanese()
    {
        using var rig = new Rig(900, new[] { "吸収", "給仕様", "旧仕様" }, new[] { "使用書", "仕様書" });
        var w = rig.Window;
        rig.History.Add(new DictationResult("明日までに旧仕様の資料を確認します。", DateTime.Today.AddHours(10), ResultStatus.Inserted, null, "cohere"));
        DictationResult last = rig.History.Add(new DictationResult("この使用書を確認してください。", DateTime.Today.AddHours(10).AddMinutes(2), ResultStatus.Inserted, null, "cohere"));
        Pump();
        Console.WriteLine($"     DPI {w.DeviceDpi}");

        // History: the list is as tall as its results and the actions sit right under them.
        Control list = rig.Find("historyList"), rows = rig.Find("historyRows"), actions = rig.Find("resultButtons"), card = rig.Find("historyCard");
        Rectangle listBox = rig.Bounds(list), actionBox = rig.Bounds(actions), cardBox = rig.Bounds(card);
        int padding = card.Padding.Bottom;
        Console.WriteLine($"     list {listBox.Height} (rows {rows.Height}), actions {actionBox.Top - listBox.Bottom} below the list, card ends {cardBox.Bottom - actionBox.Bottom} below the actions (padding {padding})");
        Expect(list.Height == rows.Height, "the list is exactly as tall as two results");
        Expect(actionBox.Top - listBox.Bottom <= rig.Scale(12), "the actions follow the last result directly");
        Expect(cardBox.Bottom - actionBox.Bottom <= padding + rig.Scale(8), "no empty band under Copy / Correct selection / Clear history");
        Save(w, "history-ja");

        // Words to review: light rows of tags, no permanent form.
        Expect(rig.Find("dictionaryTitle").Text == "要注意語" && rig.Find("newGroup").Text == "＋ 新しい組", "a compact header with ＋ 新しい組");
        Expect(rig.Rows().SequenceEqual(new[] { "吸収 / 給仕様 / 旧仕様", "使用書 / 仕様書" }), "one row per group, spellings in order");
        Expect(rig.Editor == null && rig.All("groupTerm").Length == 0, "no form until a row is opened");
        Control first = rig.Row("吸収");
        Expect(first.Height >= rig.Scale(44) && first.TabStop, $"rows are tap-sized ({first.Height}px) and reachable with Tab");
        Expect(first.AccessibleName == "吸収、給仕様、旧仕様を編集", "the row says what it opens: " + first.AccessibleName);
        Rectangle groupsBox = rig.Bounds(rig.Find("dictionaryGroups"));
        Expect(rig.All("dictionaryGroup").All(r => rig.Bounds(r).Right <= groupsBox.Right), "rows stay inside the card");

        // A row opens one editor in its place.
        first.Focus();
        Key(first, Keys.Enter);
        TextBox[] fields = rig.Fields();
        Expect(rig.Editor != null && fields.Select(f => f.Text).SequenceEqual(new[] { "吸収", "給仕様", "旧仕様" }), "Enter on a row opens its editor with a field per spelling");
        Expect(rig.Rows().SequenceEqual(new[] { "使用書 / 仕様書" }), "the editor takes the row's place");
        Expect(rig.Focused() == fields[0], "the first field has the focus");
        Expect(!rig.Find("saveGroup").Enabled && rig.All("removeGroup").Length == 1, "Save waits for a change; Remove is there for an existing group");
        Expect(rig.All("removeTerm").Length == 3, "three spellings can each be removed");
        Expect(fields.All(f => f.Parent!.Height >= rig.Scale(36)), "fields are full height");
        Expect(fields.Select(f => rig.Bounds(f.Parent!).Top).Distinct().Count() == 1, "three fields share one line at this width");
        Rectangle editorBox = rig.Bounds(rig.Editor!);
        Expect(new[] { "addTerm", "removeGroup", "cancelGroup", "saveGroup" }.All(n => editorBox.Contains(rig.Bounds(rig.Find(n)))), "the actions sit inside the editor");
        Save(w, "editor-ja");

        // Tab order: fields (with their ×), Add, Remove, Cancel, Save (once there is something to save).
        Type(fields[2], "旧仕様書");
        var order = new List<string>();
        Control? at = fields[2];
        for (int i = 0; i < 5; i++)
        {
            w.SelectNextControl(at!, true, true, true, true);
            at = rig.Focused();
            order.Add(at?.Name ?? "-");
        }
        Expect(order.SequenceEqual(new[] { "removeTerm", "addTerm", "removeGroup", "cancelGroup", "saveGroup" }), "Tab goes through the editor in order: " + string.Join(", ", order));
        Type(rig.Fields()[2], "旧仕様");
        Expect(!rig.Find("saveGroup").Enabled, "back to the saved spellings, nothing to save");

        // Add a spelling, Enter saves, focus returns to the row.
        Click(rig.Find("addTerm"));
        fields = rig.Fields();
        Expect(fields.Length == 4 && rig.Focused() == fields[3] && fields[3].AccessibleName == "表記 4", "+ 表記を追加 adds a focused field");
        Type(fields[3], "九仕様");
        Expect(rig.Find("saveGroup").Enabled, "a change can be saved");
        Key(fields[3], Keys.Enter);
        Expect(rig.Editor == null && rig.Rows().ElementAtOrDefault(0) == "吸収 / 給仕様 / 旧仕様 / 九仕様", "Enter saves the group");
        Expect(rig.Focused() == rig.Row("吸収"), "the saved row has the focus");
        Expect(new CorrectionDictionary(rig.Path).Groups[0].SequenceEqual(new[] { "吸収", "給仕様", "旧仕様", "九仕様" }), "the file holds the change");

        // Remove a field, Save with the button.
        Click(rig.Row("吸収"));
        Click(rig.All("removeTerm").OrderBy(c => rig.Bounds(c).Left + rig.Bounds(c).Top * 10).Last());
        Expect(rig.Fields().Length == 3, "× removes its field");
        Click(rig.Find("saveGroup"));
        Expect(rig.Rows().ElementAtOrDefault(0) == "吸収 / 給仕様 / 旧仕様", "the group is saved without it");

        // Esc cancels without saving; another row closes the open editor.
        Click(rig.Row("使用書"));
        Expect(rig.All("removeTerm").Length == 0, "a pair keeps both fields (no ×)");
        Type(rig.Fields()[1], "仕様書類");
        Click(rig.Row("吸収"));
        Expect(rig.Fields().Select(f => f.Text).SequenceEqual(new[] { "吸収", "給仕様", "旧仕様" }) && rig.All("groupEditor").Length == 1, "opening another row leaves one editor");
        Key(rig.Fields()[0], Keys.Escape);
        Expect(w.Visible && rig.Editor == null && rig.Rows().ElementAtOrDefault(1) == "使用書 / 仕様書" && rig.Focused() == rig.All("dictionaryGroup").FirstOrDefault(), "Esc closes the editor unchanged, keeps the window and returns to the row: " + string.Join(" | ", rig.Rows()) + " editor=" + (rig.Editor != null) + " focus=" + rig.Focused()?.Name);

        // New group on top; a shared spelling joins its group; Remove.
        Click(rig.Find("newGroup"));
        fields = rig.Fields();
        Expect(fields.Length == 2 && fields.All(f => f.Text.Length == 0) && rig.Bounds(rig.Editor!).Top < rig.Bounds(rig.Row("吸収")).Top, "＋ 新しい組 opens two empty fields on top");
        Expect(rig.All("removeGroup").Length == 0 && !rig.Find("saveGroup").Enabled, "a new group has no Remove and nothing to save yet");
        Type(fields[0], "休止用");
        Type(fields[1], "旧仕様");
        Click(rig.Find("saveGroup"));
        Expect(rig.Rows().SequenceEqual(new[] { "吸収 / 給仕様 / 旧仕様 / 休止用", "使用書 / 仕様書" }), "a shared spelling joins its group");
        Click(rig.Find("newGroup"));
        Type(rig.Fields()[0], "こう");
        Type(rig.Fields()[1], "高");
        Key(rig.Fields()[1], Keys.Enter);
        Expect(rig.Rows().Last() == "こう / 高", "a new group is added at the end");
        Click(rig.Row("こう"));
        Click(rig.Find("removeGroup"));
        Expect(rig.Rows().Length == 2 && rig.Editor == null, "Remove deletes the group");
        Expect(new CorrectionDictionary(rig.Path).Groups.Count == 2, "the file follows");

        // Correction from History: under the actions, a meaningful default, Enter saves it as a suggestion.
        var body = w.Controls.Find("historyText", true).Cast<RichTextBox>().First(t => t.Text == last.Text);
        body.Focus();
        body.Select(2, 3);
        Pump();
        Click(rig.Find("correctSelection"));
        Control correction = rig.Find("correction");
        var replacement = (TextBox)rig.Find("replacement");
        Expect(correction.Visible && rig.Find("correctionSource").Text == "使用書", "the correction opens with the selected words");
        Expect(replacement.Text == "仕様書" && replacement.SelectionLength == replacement.Text.Length && rig.Focused() == replacement,
            "it starts on the group's next spelling, selected to type over");
        Rectangle fix = rig.Bounds(correction);
        actionBox = rig.Bounds(actions);
        cardBox = rig.Bounds(card);
        Expect(fix.Top - actionBox.Bottom <= rig.Scale(12) && cardBox.Bottom - fix.Bottom <= padding + rig.Scale(8), "the correction sits right under the actions, no band below");
        Expect(!rig.Find("correctSelection").Enabled, "Correct selection waits while the correction is open");
        Save(w, "correct-ja");
        Key(replacement, Keys.Escape);
        Expect(w.Visible && !correction.Visible && body.Text == last.Text && rig.Focused() == body, "Esc closes the correction unchanged and keeps the window");

        body.Focus();
        body.Select(2, 3);
        Pump();
        Click(rig.Find("correctSelection"));
        Type(replacement, "取扱書");
        Key(replacement, Keys.Enter);
        Expect(last.Text == "この取扱書を確認してください。" && rig.Rows().ElementAtOrDefault(1) == "使用書 / 仕様書 / 取扱書", "Enter corrects the text and adds the spelling to its group");

        var other = w.Controls.Find("historyText", true).Cast<RichTextBox>().First(t => t.Text.StartsWith("明日", StringComparison.Ordinal));
        other.Focus();
        other.Select(9, 2);
        Pump();
        Click(rig.Find("correctSelection"));
        Expect(replacement.Text == "資料" && !rig.Find("applyOnce").Enabled, "an ungrouped selection starts as itself; nothing to apply until changed");
        Type(replacement, "書類");
        Click(rig.Find("applyOnce"));
        Expect(other.Text == "明日までに旧仕様の書類を確認します。" && rig.Rows().Length == 2, "今回だけ corrects only the text");
        other.Select(9, 2);
        Pump();
        Click(rig.Find("correctSelection"));
        Click(rig.Find("cancelCorrection"));
        Expect(!correction.Visible, "キャンセル closes the correction");

        // Many results: the list stops growing and scrolls.
        for (int i = 0; i < 12; i++) rig.History.Add(new DictationResult("結果 " + i, DateTime.Now, ResultStatus.Inserted, null, "cohere"));
        Pump();
        Expect(list.Height == rig.Scale(230) && rows.Height > list.Height, $"with many results the list stays {list.Height}px and scrolls");

        Click(rig.Find("navSettings"));
        var typing = new CorrectionDictionary(rig.Path);
        Expect(typing.TryLearn([new("あおい", "青井", "葵")]), "another process confirms a name");
        Click(rig.Find("navHistory"));
        Expect(rig.Rows().Contains("青井 / 葵"), "the confirmed pair appears in the running app's words list");
        Click(rig.Row("青井"));
        Click(rig.Find("removeGroup"));
        typing.Refresh();
        Expect(typing.Index.Candidates("あおい", "青井") == null && rig.Rows().Length == 2,
            "removing a learned pair also removes its typing lookup");
    }

    private static void English()
    {
        using var rig = new Rig(480, new[] { "colour", "color" }, new[] { "grey", "gray", "greige", "dove-grey" });
        rig.History.Add(new DictationResult("The grey colour.", DateTime.Now, ResultStatus.Inserted, null, "cohere"));
        Pump();
        Expect(rig.Find("dictionaryTitle").Text == "Words to review" && rig.Find("newGroup").Text == "+ New group", "English header");
        Expect(rig.Find("copyButton").Text == "Copy" && rig.Find("correctSelection").Text == "Correct selection", "English actions");
        Click(rig.Row("grey"));
        TextBox[] fields = rig.Fields();
        Expect(fields[0].AccessibleName == "Spelling 1" && rig.Find("addTerm").Text == "+ Add spelling" && rig.Find("saveGroup").Text == "Save" &&
            rig.Find("cancelGroup").Text == "Cancel" && rig.Find("removeGroup").Text == "Remove", "English editor");
        Expect(rig.All("removeTerm")[0].AccessibleName!.StartsWith("Remove spelling", StringComparison.Ordinal), "English × names");
        Rectangle editor = rig.Bounds(rig.Editor!);
        Expect(fields.All(f => editor.Contains(rig.Bounds(f.Parent!))) && new[] { "addTerm", "removeGroup", "cancelGroup", "saveGroup" }.All(n => editor.Contains(rig.Bounds(rig.Find(n)))),
            "a narrow window wraps fields and actions inside the editor");
        Expect(fields.Select(f => rig.Bounds(f.Parent!).Top).Distinct().Count() > 1, "four fields wrap onto more lines when narrow");
        Save(rig.Window, "editor-en-narrow");
        Key(fields[0], Keys.Escape);
        UiLanguage.Apply("ja");
        Pump();
        Expect(rig.Find("newGroup").Text == "＋ 新しい組" && rig.Row("colour").AccessibleName == "colour、colorを編集", "switching the language relabels the rows");
        UiLanguage.Apply("en");
    }

    private static void Save(Form window, string name)
    {
        string dir = Path.Combine(Path.GetTempPath(), "koetype-words-review");
        Directory.CreateDirectory(dir);
        using var bmp = new Bitmap(window.Width, window.Height);
        window.DrawToBitmap(bmp, new Rectangle(Point.Empty, bmp.Size));
        string file = Path.Combine(dir, $"{name}-{window.DeviceDpi}.png");
        bmp.Save(file);
        Console.WriteLine("     picture: " + file);
    }
}
