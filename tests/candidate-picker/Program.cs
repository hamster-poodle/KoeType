using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using KoeType.Desktop;

// Spelling groups (吸収 / 給仕様 / 旧仕様): any member found in recognised text offers its whole group. Enter keeps the
// recognised spelling, Space cycles the group. Groups are registered and edited in the app's own window, earlier
// dictionaries of single pairs read as groups, and only the chosen text is typed. The typing part uses a separate test
// window started by this program; every dictionary lives in a temporary folder, and the user's dictionary, settings
// and apps are not touched. While the picker is open, Space and Enter are taken for the whole desktop for a moment.
internal static class CandidatePickerTests
{
    private static int failures;

    private static void Expect(bool ok, string what)
    {
        Console.WriteLine((ok ? "PASS " : "FAIL ") + what);
        if (!ok) failures++;
    }

    [STAThread]
    private static int Main(string[] args)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        if (args.Length == 2 && args[0] == "--target") return TargetWindow.Run(args[1]);

        Locales();
        UiLanguage.Apply("ja");
        string folder = Path.Combine(Path.GetTempPath(), "koetype-candidates-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, "dictionary.json");
        try
        {
            Legacy(folder);
            Rules(folder);
            Choices();
            Group(path);
            var context = new ApplicationContext();
            var start = new System.Windows.Forms.Timer { Interval = 1 };
            start.Tick += async (_, _) =>
            {
                start.Stop();
                try
                {
                    await PickerAsync();
                    await TypingAsync(path);
                }
                catch (Exception ex)
                {
                    Expect(false, "no exception: " + ex);
                }
                finally
                {
                    context.ExitThread();
                }
            };
            start.Start();
            Application.Run(context);
            Expect(Directory.GetFiles(folder, "*.tmp").Length == 0, "no temporary files are left beside the dictionary");
        }
        finally
        {
            Directory.Delete(folder, true);
        }

        Console.WriteLine(failures == 0 ? "ALL PASS" : $"{failures} FAILED");
        return failures == 0 ? 0 : 1;
    }

    private static readonly (string Key, string Ja, string En)[] Strings =
    {
        ("desktop.dictionary.saveCandidate", "変換候補に登録", "Save as a suggestion"),
        ("desktop.dictionary.watchWords", "要注意語", "Words to review"),
        ("desktop.dictionary.addTerm", "表記を追加", "Add spelling"),
        ("desktop.dictionary.cancel", "キャンセル", "Cancel"),
        ("desktop.dictionary.term", "表記 {n}", "Spelling {n}"),
        ("desktop.dictionary.removeTerm", "表記 {n}を削除", "Remove spelling {n}"),
        ("desktop.dictionary.edit", "{terms}を編集", "Edit {terms}"),
        ("desktop.dictionary.editor", "表記の組", "Spellings"),
        ("desktop.dictionary.save", "保存", "Save"),
        ("desktop.dictionary.newGroup", "新しい組", "New group"),
        ("desktop.candidates.title", "変換候補", "Choose spelling"),
        ("desktop.candidates.hint", "Space 次の候補　Enter 決定　Esc 取消", "Space next · Enter choose · Esc cancel"),
        ("desktop.candidates.asHeard", "そのまま", "as heard"),
    };

    /// <summary>Every embedded desktop catalog translates the dictionary and candidate strings, read from the resource.</summary>
    private static void Locales()
    {
        var assembly = typeof(UiLanguage).Assembly;
        string[] codes = assembly.GetManifestResourceNames()
            .Where(n => n.StartsWith("KoeType.Locales.", StringComparison.Ordinal) && n.EndsWith(".json", StringComparison.Ordinal) && n != "KoeType.Locales.shared.json")
            .Select(n => n["KoeType.Locales.".Length..^".json".Length]).OrderBy(c => c, StringComparer.Ordinal).ToArray();
        var gaps = new List<string>();
        foreach (string code in codes)
        {
            using var stream = assembly.GetManifestResourceStream("KoeType.Locales." + code + ".json")!;
            using var document = System.Text.Json.JsonDocument.Parse(stream);
            var strings = document.RootElement.GetProperty("strings");
            foreach (var (key, _, en) in Strings)
            {
                string? value = strings.TryGetProperty(key, out var item) ? item.GetString() : null;
                if (string.IsNullOrWhiteSpace(value) || value == en) gaps.Add(code + " " + key);
                else if (LocaleCatalog.Get(code, key) != value) gaps.Add(code + " " + key + " (not loaded)");
            }
        }
        Expect(codes.Length >= 30, $"{codes.Length} desktop catalogs are embedded");
        Expect(SpeechLanguageChoice.SupportedTags.OrderBy(x => x, StringComparer.Ordinal)
            .SequenceEqual("ar de el en es fr it ja ko nl pl pt vi zh".Split(' ')), "14 manual display languages");
        Expect(UiLanguage.Normalize("ru") == UiLanguage.SystemPreference && LocaleCatalog.Match("ru-RU") == "ru",
            "system-only language is not a manual preference");
        UiLanguage.Apply("pt-PT");
        Expect(UiLanguage.Code == "pt-BR" && UiLanguage.Normalize("zh-TW") == "zh", "regional display preferences");
        Expect(gaps.Count == 0, $"every catalog translates the {Strings.Length} dictionary/candidate strings" + (gaps.Count == 0 ? "" : ": " + string.Join(", ", gaps)));
        UiLanguage.Apply("en");
        Expect(Strings.All(k => UiLanguage.Text(k.Key, k.Ja, k.En) == k.En), "English uses the built-in text");
        UiLanguage.Apply("ja");
        Expect(Strings.All(k => UiLanguage.Text(k.Key, k.Ja, k.En) == k.Ja), "Japanese uses the built-in text");
    }

    private static string[][] Snapshot(CorrectionDictionary dictionary) => dictionary.Groups.Select(g => g.ToArray()).ToArray();

    private static bool Same(CorrectionDictionary dictionary, params string[][] expected) =>
        Snapshot(dictionary).Length == expected.Length && Snapshot(dictionary).Zip(expected).All(p => p.First.SequenceEqual(p.Second));

    /// <summary>A dictionary of single pairs from earlier versions keeps every spelling, as groups usable in both directions.</summary>
    private static void Legacy(string folder)
    {
        string path = Path.Combine(folder, "legacy.json");
        const string legacy = "{\"使用書\":\"仕様書\",\"給仕様\":\"吸収\",\"旧仕様\":\"吸収\",\"仕様書\":\"仕様書類\"}";
        File.WriteAllText(path, legacy);
        byte[] before = File.ReadAllBytes(path);
        var dictionary = new CorrectionDictionary(path);
        Expect(dictionary.Available, "an earlier pair dictionary is read");
        Expect(Same(dictionary, new[] { "使用書", "仕様書", "仕様書類" }, new[] { "給仕様", "吸収", "旧仕様" }),
            "pairs become groups in file order; pairs sharing a spelling join");
        Expect(File.ReadAllBytes(path).SequenceEqual(before), "reading leaves the file untouched");

        var from = dictionary.FindMatches("吸収");
        Expect(from.Count == 1 && from[0].Candidates.SequenceEqual(new[] { "吸収", "旧仕様", "給仕様" }),
            "a former replacement now offers its former sources (reverse direction)");
        var back = dictionary.FindMatches("仕様書類");
        Expect(back.Count == 1 && back[0].Candidates.SequenceEqual(new[] { "仕様書類", "使用書", "仕様書" }), "a chained pair is one group");

        Expect(dictionary.TryAddEquivalent("こえ", "KoeType"), "a change rewrites the file in the group format");
        var reopened = new CorrectionDictionary(path);
        Expect(Same(reopened, new[] { "使用書", "仕様書", "仕様書類" }, new[] { "給仕様", "吸収", "旧仕様" }, new[] { "こえ", "KoeType" }),
            "every earlier spelling survives the rewrite");
        Expect(File.ReadAllText(path).Contains("\"groups\""), "the file now holds groups");

        foreach (string broken in new[] { "{\"使用書\":", "{\"同じ\":\"同じ\"}", "[\"a\",\"b\"]", "{\"groups\":[[\"一つ\"]]}" })
        {
            string bad = Path.Combine(folder, "broken.json");
            File.WriteAllText(bad, broken);
            var unreadable = new CorrectionDictionary(bad);
            bool refused = !unreadable.Available && !unreadable.TryAddEquivalent("あ", "い") && !unreadable.TrySaveGroup(null, new[] { "あ", "い" });
            Expect(refused && File.ReadAllText(bad) == broken, "an unreadable dictionary is never overwritten: " + broken);
        }
    }

    private static void Rules(string folder)
    {
        string path = Path.Combine(folder, "rules.json");
        var dictionary = new CorrectionDictionary(path);
        Expect(dictionary.FindMatches("吸収").Count == 0, "an empty dictionary finds nothing");
        Expect(!dictionary.TrySaveGroup(null, new[] { "吸収" }) && !dictionary.TrySaveGroup(null, new[] { "吸収", " 吸収 " }),
            "a group needs two different spellings");
        Expect(CorrectionDictionary.CleanTerms(new[] { " 吸収 ", "", "給仕様", "吸収", "  ", "旧仕様" }).SequenceEqual(new[] { "吸収", "給仕様", "旧仕様" }),
            "fields are trimmed; empty and repeated ones are dropped");
        Expect(dictionary.TrySaveGroup(null, new[] { "吸収", "給仕様", "旧仕様", "" }) &&
            Same(dictionary, new[] { "吸収", "給仕様", "旧仕様" }), "three spellings are one group");
        Expect(dictionary.TrySaveGroup(null, new[] { "TCP/IP", "TCP-IP" }) && dictionary.TryRemoveGroup(1), "a spelling may contain a slash");
        Expect(dictionary.TrySaveGroup(null, new[] { "仕様", "使用" }), "a second group");

        Expect(dictionary.FindMatches("今日は晴れです").Count == 0, "text without a saved spelling has no candidates");
        const string text = "旧仕様の仕様と吸収と給仕様";
        var found = dictionary.FindMatches(text);
        Expect(found.Select(m => (m.Start, m.Source)).SequenceEqual(new[] { (0, "旧仕様"), (4, "仕様"), (7, "吸収"), (10, "給仕様") }),
            "every member is found; the longest spelling wins over one inside it");
        Expect(found[3].Candidates.SequenceEqual(new[] { "給仕様", "旧仕様", "吸収" }), "candidates start with the recognised spelling and wrap around");
        Expect(CorrectionDictionary.Compose(text, found, new[] { 0, 0, 0, 0 }) == text, "choice 0 everywhere leaves the text unchanged");
        Expect(CorrectionDictionary.Compose(text, found, new[] { 2, 1, 1, 1 }) == "給仕様の使用と給仕様と旧仕様", "each occurrence takes its own choice");

        // The scan does not depend on the order of the groups.
        string other = Path.Combine(folder, "rules-reversed.json");
        var reversed = new CorrectionDictionary(other);
        reversed.TrySaveGroup(null, new[] { "使用", "仕様" });
        reversed.TrySaveGroup(null, new[] { "旧仕様", "吸収", "給仕様" });
        Expect(reversed.FindMatches(text).Select(m => (m.Start, m.Source)).SequenceEqual(found.Select(m => (m.Start, m.Source))),
            "overlapping spellings match the same way whatever the group order");

        // A spelling belongs to one group: sharing one joins the groups, in a fixed order.
        Expect(dictionary.TrySaveGroup(null, new[] { "九仕様", "旧仕様" }) &&
            Same(dictionary, new[] { "吸収", "給仕様", "旧仕様", "九仕様" }, new[] { "仕様", "使用" }), "a shared spelling joins the earlier group");
        Expect(dictionary.TrySaveGroup(1, new[] { "使用", "仕様", "吸収" }) &&
            Same(dictionary, new[] { "吸収", "給仕様", "旧仕様", "九仕様", "使用", "仕様" }), "editing a group to share a spelling joins both");
        Expect(dictionary.TrySaveGroup(0, new[] { "吸収", "給仕様", "旧仕様" }) && Same(dictionary, new[] { "吸収", "給仕様", "旧仕様" }),
            "editing a group drops the spellings taken out of it");
        Expect(Same(new CorrectionDictionary(path), new[] { "吸収", "給仕様", "旧仕様" }), "groups survive a reload");
        Expect(dictionary.TryRemoveGroup(0) && dictionary.Groups.Count == 0 && new CorrectionDictionary(path).Groups.Count == 0, "a group is removed");
    }

    private static void Choices()
    {
        const string text = "吸収と給仕様";
        var matches = new[]
        {
            new DictionaryMatch(0, "吸収", new[] { "吸収", "給仕様", "旧仕様" }),
            new DictionaryMatch(3, "給仕様", new[] { "給仕様", "旧仕様", "吸収" }),
        };
        var session = new CandidateSession(text, matches);
        Expect(session.Current == 0 && session.Highlight == 0 && session.CandidateCount == 3 && session.Candidate(0) == "吸収",
            "each match starts on the recognised spelling");
        Expect(session.Preview() == ("", "吸収", "と給仕様"), "the preview starts on the recognised spelling");
        session.Next();
        Expect(session.Preview().Current == "給仕様", "Space: the second spelling");
        session.Next();
        Expect(session.Preview().Current == "旧仕様", "Space again: the third spelling");
        session.Next();
        Expect(session.Highlight == 0, "Space wraps around the whole group");
        session.Next();
        session.Next();
        Expect(!session.Confirm() && session.Current == 1 && session.Highlight == 0, "Enter keeps the choice; the next match starts on its recognised spelling");
        Expect(session.Preview() == ("旧仕様と", "給仕様", ""), "an earlier choice shows in the preview");
        bool threw = false;
        try { _ = session.Result; } catch (InvalidOperationException) { threw = true; }
        Expect(threw, "no text exists before every match is chosen");
        Expect(session.Confirm() && session.Done && session.Result == "旧仕様と給仕様", "Enter alone keeps the recognised spelling");

        const string mixed = "😀吸収と給仕様、給仕様と吸収";
        var all = new[] { matches[0] with { Start = 2 }, matches[1] with { Start = 5 },
                          matches[1] with { Start = 9 }, matches[0] with { Start = 13 } };
        var (preview, pending) = CorrectionDictionary.ApplyDecisions(mixed, all, new int?[] { 2, null, 2, null });
        var partial = new CandidateSession(preview, pending);
        Expect(pending.Count == 2 && partial.Preview() == ("😀旧仕様と", "給仕様", "、吸収と吸収"),
            "a longer automatic spelling shifts the next unresolved word");
        partial.Next();
        partial.Confirm();
        Expect(partial.Preview() == ("😀旧仕様と旧仕様、吸収と", "吸収", ""), "a shorter automatic spelling shifts it back");
        partial.Next();
        partial.ApplyToSameWord();
        Expect(partial.Confirm() && partial.Result == "😀旧仕様と旧仕様、吸収と給仕様",
            "applying a manual choice to repeats leaves resolved occurrences alone");
    }

    /// <summary>The group the typing test chooses from. The History page itself is covered by tests/words-review.</summary>
    private static void Group(string path)
    {
        var dictionary = new CorrectionDictionary(path);
        Expect(dictionary.TrySaveGroup(null, new[] { "吸収", "給仕様", "旧仕様" }) && Same(new CorrectionDictionary(path), new[] { "吸収", "給仕様", "旧仕様" }),
            "the typing test's group is saved");
    }

    private static async Task PickerAsync()
    {
        var matches = new[]
        {
            new DictionaryMatch(0, "吸収", new[] { "吸収", "給仕様", "旧仕様" }),
            new DictionaryMatch(3, "こえ", new[] { "こえ", "KoeType" }),
        };
        Rectangle near = new Rectangle(Screen.PrimaryScreen!.WorkingArea.Left + 40, Screen.PrimaryScreen.WorkingArea.Top + 200, 46, 26);

        // Keys and clicks without the desktop keyboard: the window is never activated.
        bool held = false, target = true;
        var picker = new CandidatePicker(new CandidateSession("吸収とこえ", matches), () => target, _ => held);
        IntPtr before = NativeMethods.GetForegroundWindow();
        Task<CandidateChoice> run = picker.RunAsync(near, 1f, CancellationToken.None);
        await Task.Delay(150);
        Expect(picker.Visible && NativeMethods.GetForegroundWindow() == before, "the picker shows without taking the foreground");
        Expect(picker.KeysTaken, "Space and Enter are taken while choosing");
        Expect(!Probe(), "another window can't take Space/Enter meanwhile");
        Expect(picker.Bounds.Width > 0 && Screen.FromRectangle(picker.Bounds).WorkingArea.Contains(picker.Bounds), "the picker stays on screen");
        picker.OnKey(CandidatePicker.VK_SPACE);
        picker.OnKey(CandidatePicker.VK_SPACE);
        using (var shot = new Bitmap(picker.Width, picker.Height))
        {
            picker.DrawToBitmap(shot, new Rectangle(Point.Empty, shot.Size));
            string png = Path.Combine(Path.GetTempPath(), "koetype-candidate-picker.png");
            shot.Save(png);
            Console.WriteLine("     picture: " + png);
        }

        picker.OnKey(CandidatePicker.VK_RETURN);
        Expect(!run.IsCompleted, "one of two matches chosen: nothing is returned yet");
        Expect(picker.Text.EndsWith("こえ", StringComparison.Ordinal), "Enter immediately refreshes the next word");
        picker.OnKey((int)Keys.Up);
        picker.OnKey((int)Keys.Left);
        Expect(picker.Session.Preview() == ("", "旧仕様", "とKoeType"), "moving back preserves both selections");
        picker.OnKey((int)Keys.Right);
        Expect(picker.Session.Preview() == ("旧仕様と", "KoeType", ""), "moving forward preserves a longer spelling");
        picker.OnKey((int)Keys.Tab);
        Expect(picker.Session.Current == 0 && !run.IsCompleted, "Tab wraps without committing");
        picker.OnKey((int)Keys.Left);
        held = true;
        picker.Pick(1);
        await Task.Delay(200);
        Expect(!run.IsCompleted, "nothing is returned while Enter/Space is still held");
        Expect(!Probe(), "the keys stay taken until they are released");
        held = false;
        CandidateChoice choice = await run;
        Expect(choice.Text == "旧仕様とKoeType" && choice.Reason == null, "Space Space Enter and a click on the second row are returned");
        Expect(Probe(), "Space and Enter are released afterwards");

        var repeated = new CandidatePicker(new CandidateSession("a b a", new[]
        {
            new DictionaryMatch(0, "a", new[] { "a", "b", "long" }),
            new DictionaryMatch(2, "b", new[] { "b", "long", "a" }),
            new DictionaryMatch(4, "a", new[] { "a", "long", "b" })
        }), () => target, _ => false);
        var batch = repeated.RunAsync(near, 1f, CancellationToken.None);
        repeated.OnKey((int)Keys.Up);
        repeated.OnKey((int)(Keys.Shift | Keys.Enter));
        Expect(!batch.IsCompleted && repeated.Session.Preview() == ("", "long", " b long"),
            "apply by original word and spelling, without committing");
        repeated.OnKey((int)(Keys.Shift | Keys.Tab));
        Expect(repeated.Session.Current == 2, "Shift+Tab wraps backwards");
        repeated.OnKey((int)Keys.Down);
        repeated.OnKey((int)Keys.Left);
        repeated.OnKey((int)(Keys.Control | Keys.Enter));
        Expect((await batch.WaitAsync(TimeSpan.FromSeconds(2))).Text == "long b b", "commit all from middle after individual override");

        var lost = new CandidatePicker(new CandidateSession("吸収", matches.Take(1).ToArray()), () => target, _ => false);
        Task<CandidateChoice> moved = lost.RunAsync(near, 1f, CancellationToken.None);
        target = false;
        CandidateChoice away = await moved;
        Expect(away.Text == null && away.Reason == "入力先が変わったため、入力していません。", "switching away ends the choice without typing");
        Expect(Probe(), "keys are released after switching away");

        target = true;
        using var cancel = new CancellationTokenSource();
        var esc = new CandidatePicker(new CandidateSession("吸収", matches.Take(1).ToArray()), () => target, _ => false);
        Task<CandidateChoice> escaped = esc.RunAsync(near, 1f, cancel.Token);
        await Task.Delay(50);
        cancel.Cancel();
        CandidateChoice none = await escaped;
        Expect(none.Text == null && none.Reason == "取り消したため、入力していません。", "Esc (cancel) ends the choice without typing");
        Expect(Probe(), "keys are released after cancelling");
    }

    /// <summary>
    /// Use the real permission decision and notice without elevating either app, changing
    /// system settings or writing the desktop clipboard.
    /// </summary>
    private static void AccessRecovery(TargetSnapshot start, string chosenText)
    {
        const int normal = 0x2000, high = 0x3000;
        var field = new FocusedElementInfo
        {
            RuntimeId = new[] { 3, 1 }, IsEnabled = true, ControlTypeId = System.Windows.Automation.ControlType.Edit.Id
        };
        InsertOutcome? Check(int? app, int? child, FocusedElementInfo? info = null) =>
            TargetGuard.CheckField(IntPtr.Zero, info, info, normal, app, child);
        var blocked = Check(high, high);
        Expect(blocked is { OfferCopy: true, Status: ResultStatus.NotInserted, Reason: "管理者として実行中のアプリには入力できません。" },
            "an elevated window without UI Automation explains the privilege difference");
        Expect(Check(normal, high, field) is { OfferCopy: true } child && child.Reason == blocked?.Reason,
            "a separately hosted, elevated field is blocked too");
        Expect(Check(null, null) is { OfferCopy: true } unknown && unknown.Reason != blocked?.Reason,
            "an unreadable token refuses input without asserting elevation");
        Expect(Check(normal, normal) is { OfferCopy: false } && Check(normal, normal, field) == null,
            "normal access still requires a verified field");
        field.ValueReadOnly = true;
        Expect(Check(normal, normal, field) is { OfferCopy: false, Reason: "選ばれている欄は読み取り専用です。" },
            "read-only is not a permission prompt");
        if (blocked == null) return;

        var history = new ResultHistory();
        var result = history.Add(new DictationResult(chosenText, blocked.Status, blocked.Reason));
        string? copied = null;
        using var notice = new InputAccessNotice(result, s => { copied = s; return true; });
        notice.Show();
        Application.DoEvents();
        var layout = notice.Controls.OfType<TableLayoutPanel>().Single();
        var button = layout.Controls.OfType<Button>().Single();
        var label = layout.Controls.OfType<Label>().Single();
        Expect(label.Text == blocked.Reason && button.Text == "最後の結果をコピー" && copied == null &&
            TargetSnapshot.Capture().FocusWindow == start.FocusWindow, "notice shows the reason without copying or stealing focus");
        Expect(Screen.FromHandle(start.Foreground).WorkingArea.Contains(notice.Bounds) &&
            notice.ClientRectangle.Contains(layout.Bounds) && layout.ClientRectangle.Contains(button.Bounds) &&
            layout.ClientRectangle.Contains(label.Bounds), "the complete reason and copy action fit on the target screen");
        button.PerformClick();
        Expect(copied == chosenText && !notice.Visible && history.Latest?.Text == chosenText,
            "one click copies the corrected result and keeps it in history");
        UiLanguage.Apply("en");
        Expect(result.DisplayNote == "Can't type into apps running as administrator." && InputAccessNotice.CopyLabel == "Copy last result",
            "the permission reason and action follow the display language");
        UiLanguage.Apply("ja");
    }

    /// <summary>
    /// Real keys into a separate test field with the group 吸収 / 給仕様 / 旧仕様 registered in the editor above: every
    /// member reaches each of the other two, and Enter alone keeps the recognised spelling.
    /// </summary>
    private static async Task TypingAsync(string path)
    {
        string output = Path.Combine(Path.GetTempPath(), "koetype-candidate-target-" + Guid.NewGuid() + ".txt");
        using Process child = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, $"--target \"{output}\"") { UseShellExecute = false })!;
        NativeMethods.AllowSetForegroundWindow(child.Id);
        try
        {
            TargetSnapshot? start = null;
            for (int i = 0; i < 100 && start == null; i++)
            {
                await Task.Delay(100);
                TargetSnapshot now = TargetSnapshot.Capture();
                if (now.ProcessId == (uint)child.Id && now.FocusWindow != IntPtr.Zero) start = now;
                else if (i % 10 == 5)
                {
                    // Windows lets the process with the latest input bring a window forward; a reserved, non-printing key-up.
                    child.Refresh();
                    Release(0xFF);
                    NativeMethods.SetForegroundWindow(child.MainWindowHandle);
                }
            }
            if (start == null)
            {
                Expect(false, "the test window came to the front (Windows refused the foreground)");
                return;
            }

            Task<FocusedElementInfo?> startFocus = FocusedElementInfo.QueryAsync(TimeSpan.FromMilliseconds(800));
            var original = new FocusedElementInfo { RuntimeId = new[] { 3, 1 }, IsEnabled = true };
            var other = new FocusedElementInfo { RuntimeId = new[] { 3, 2 }, IsEnabled = true };
            Expect(TargetGuard.Check(start, original, start, other) is { OfferCopy: false }, "different UI fields in the same window are refused");
            original.IsPassword = true;
            other.RuntimeId = original.RuntimeId;
            Expect(TargetGuard.Check(start, original, start, other) is { OfferCopy: false }, "a password field at recording start is refused");
            original.IsPassword = false;
            other.IsPassword = true;
            Expect(TargetGuard.Check(start, original, start, other) is { OfferCopy: false }, "a password field at insertion time is refused");
            var dictionary = new CorrectionDictionary(path);
            const string text = "吸収、吸収、給仕様、給仕様、旧仕様、旧仕様、吸収";
            IReadOnlyList<DictionaryMatch> matches = dictionary.FindMatches(text);
            Expect(matches.Count == 7, "seven occurrences to choose");
            using var cancellation = new CancellationTokenSource();
            var picker = new CandidatePicker(new CandidateSession(text, matches), () => CandidatePicker.StillTarget(start));
            Task<CandidateChoice> choosing = picker.RunAsync(new Rectangle(200, 300, 46, 26), 1f, cancellation.Token);
            await Task.Delay(200);

            // Real keys only while the picker holds Space/Enter and the test window is in front; never into another app.
            bool Safe() => !choosing.IsCompleted && picker.KeysTaken && TargetSnapshot.Capture().ProcessId == (uint)child.Id;
            async Task<bool> Keys(params int[] keys)
            {
                foreach (int vk in keys)
                {
                    if (!Safe()) return false;
                    Press(vk);
                    await Task.Delay(120);
                }
                return true;
            }

            const int S = CandidatePicker.VK_SPACE, E = CandidatePicker.VK_RETURN;
            const int Shift = (int)System.Windows.Forms.Keys.Shift, Ctrl = (int)System.Windows.Forms.Keys.Control;
            bool sent = await Keys((int)System.Windows.Forms.Keys.Down, Shift | E, (int)System.Windows.Forms.Keys.Right,
                (int)System.Windows.Forms.Keys.Down, (int)System.Windows.Forms.Keys.Left,
                (int)System.Windows.Forms.Keys.Tab, E, // first two choices survive revisiting
                S, E,                         // 給仕様 → 旧仕様
                S, S, E,                      // 給仕様 → 吸収
                S, E,                         // 旧仕様 → 吸収
                S, S, E);                     // 旧仕様 → 給仕様
            if (!sent)
            {
                cancellation.Cancel();
                Expect(false, "real keys were sent only to the test window (stopped: picker keys or test window not held)");
                return;
            }
            await Task.Delay(150);
            Expect(!choosing.IsCompleted, "six of seven chosen: still waiting");
            Expect(Read(output) == string.Empty, "nothing reached the target before the last choice (no Space, no Enter)");
            Expect(TargetSnapshot.Capture().FocusWindow == start.FocusWindow, "the target kept its focus");
            if (!await Keys((int)System.Windows.Forms.Keys.Up, Shift | (int)System.Windows.Forms.Keys.Tab, Ctrl | E))
            {
                cancellation.Cancel();
                Expect(false, "real keys were sent only to the test window");
                return;
            }
            CandidateChoice choice = await choosing;
            Expect(Read(output) == string.Empty, "target still empty after Shift+Tab and Ctrl+Enter");
            const string expected = "給仕様、旧仕様、旧仕様、吸収、吸収、給仕様、吸収";
            Expect(choice.Text == expected, "each spelling reaches the other two: " + choice.Text);
            if (choice.Text == null) return;

            AccessRecovery(start, choice.Text);
            Expect(Read(output) == string.Empty, "offering a copy does not paste or retry");
            InsertOutcome outcome = await TextInsertion.RunAsync(choice.Text, start, startFocus, 0, cancellation.Token);
            // The test window mirrors its field every 50 ms; a read can meet the file mid-write.
            for (int i = 0; i < 40 && Read(output) != expected; i++) await Task.Delay(50);
            Expect(outcome.Status == ResultStatus.Inserted, "the chosen text is typed: " + outcome.Status + " " + outcome.Reason);
            Expect(Read(output) == expected, "the test field holds exactly the chosen text");
        }
        finally
        {
            File.WriteAllText(output + ".quit", string.Empty);
            if (!child.WaitForExit(5000)) child.Kill();
            File.Delete(output);
            File.Delete(output + ".quit");
        }
    }

    private static string Read(string file)
    {
        try { return File.Exists(file) ? File.ReadAllText(file) : string.Empty; }
        catch (IOException) { return "?"; }
    }

    private static bool Probe()
    {
        var window = new NativeWindow();
        window.CreateHandle(new CreateParams { Parent = NativeMethods.HWND_MESSAGE });
        bool available = true;
        foreach (Keys key in new[] { Keys.Space, Keys.Enter, Keys.Tab, Keys.Up, Keys.Down, Keys.Left, Keys.Right })
        {
            if (NativeMethods.RegisterHotKey(window.Handle, 1, 0, (uint)key))
                NativeMethods.UnregisterHotKey(window.Handle, 1);
            else available = false;
        }
        window.DestroyHandle();
        return available;
    }

    private static void Release(int vk)
    {
        var up = new NativeMethods.INPUT
        {
            type = NativeMethods.INPUT_KEYBOARD,
            U = new NativeMethods.InputUnion { ki = new NativeMethods.KEYBDINPUT { wVk = (ushort)vk, dwFlags = NativeMethods.KEYEVENTF_KEYUP } },
        };
        NativeMethods.SendInput(1, new[] { up }, Marshal.SizeOf<NativeMethods.INPUT>());
    }

    private static void Press(int vk)
    {
        NativeMethods.INPUT Key(int code, bool up) => new NativeMethods.INPUT
        {
            type = NativeMethods.INPUT_KEYBOARD,
            U = new NativeMethods.InputUnion { ki = new NativeMethods.KEYBDINPUT { wVk = (ushort)code, dwFlags = up ? NativeMethods.KEYEVENTF_KEYUP : 0 } },
        };
        int modifier = (vk & (int)Keys.Shift) != 0 ? (int)Keys.ShiftKey :
            (vk & (int)Keys.Control) != 0 ? (int)Keys.ControlKey : 0;
        int key = vk & (int)Keys.KeyCode;
        var inputs = modifier == 0 ? new[] { Key(key, false), Key(key, true) } :
            new[] { Key(modifier, false), Key(key, false), Key(key, true), Key(modifier, true) };
        NativeMethods.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<NativeMethods.INPUT>());
    }

    /// <summary>A plain single-line text box in its own process; its text is mirrored to a file.</summary>
    private static class TargetWindow
    {
        public static int Run(string output)
        {
            using var form = new Form { Text = "KoeType candidate test target", StartPosition = FormStartPosition.Manual, Location = new Point(120, 120), Size = new Size(520, 160), TopMost = true };
            var box = new TextBox { Dock = DockStyle.Top, Multiline = false };
            form.Controls.Add(box);
            var timer = new System.Windows.Forms.Timer { Interval = 50 };
            long started = Environment.TickCount64;
            timer.Tick += (_, _) =>
            {
                File.WriteAllText(output, box.Text);
                if (File.Exists(output + ".quit") || Environment.TickCount64 - started > 60000) form.Close();
            };
            form.Shown += (_, _) =>
            {
                form.Activate();
                NativeMethods.SetForegroundWindow(form.Handle);
                box.Focus();
                timer.Start();
            };
            Application.Run(form);
            return 0;
        }
    }
}
