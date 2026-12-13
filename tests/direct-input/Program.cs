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
using KoeType.Spelling;

// Only the child process's plain text field receives input. The dictionary and text are test fixtures.
internal static class DirectInputTests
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
        if (args.Length != 1) throw new ArgumentException("Pass the models folder.");
        Locales();
        UiLanguage.Apply("ja");
        string folder = Directory.CreateTempSubdirectory("koetype-direct-").FullName;
        try
        {
            Legacy(folder);
            Rules(folder);
            using var context = new ApplicationContext();
            using var start = new System.Windows.Forms.Timer { Interval = 1 };
            start.Tick += async (_, _) =>
            {
                start.Stop();
                try { await TypingAsync(folder, args[0]); }
                catch (Exception ex) { Expect(false, "no exception: " + ex); }
                finally { context.ExitThread(); }
            };
            start.Start();
            Application.Run(context);
            Expect(Directory.GetFiles(folder, "*.tmp").Length == 0, "no temporary files beside the dictionary");
        }
        finally { Directory.Delete(folder, true); }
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
    };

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
        Expect(gaps.Count == 0, $"every catalog translates the {Strings.Length} dictionary strings " + string.Join(", ", gaps));
        UiLanguage.Apply("en");
        Expect(Strings.All(k => UiLanguage.Text(k.Key, k.Ja, k.En) == k.En), "English uses the built-in text");
        UiLanguage.Apply("ja");
        Expect(Strings.All(k => UiLanguage.Text(k.Key, k.Ja, k.En) == k.Ja), "Japanese uses the built-in text");
    }

    private static bool Same(CorrectionDictionary dictionary, params string[][] expected) =>
        dictionary.Groups.Count == expected.Length && dictionary.Groups.Zip(expected).All(p => p.First.SequenceEqual(p.Second));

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
        Expect(dictionary.FindMatches("吸収").Single().Candidates.SequenceEqual(new[] { "給仕様", "吸収", "旧仕様" }),
            "a former replacement now offers its former sources");
        Expect(dictionary.FindMatches("仕様書類").Single().Candidates.SequenceEqual(new[] { "使用書", "仕様書", "仕様書類" }), "a chained pair is one group");
        Expect(dictionary.TryAddEquivalent("こえ", "KoeType"), "a change rewrites the file in the group format");
        Expect(Same(new CorrectionDictionary(path), new[] { "使用書", "仕様書", "仕様書類" }, new[] { "給仕様", "吸収", "旧仕様" }, new[] { "こえ", "KoeType" }),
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
        Expect(!dictionary.TrySaveGroup(null, ["吸収"]) && !dictionary.TrySaveGroup(null, ["吸収", " 吸収 "]),
            "a group needs two different spellings");
        Expect(CorrectionDictionary.CleanTerms([" 吸収 ", "", "給仕様", "吸収", "  ", "旧仕様"]).SequenceEqual(new[] { "吸収", "給仕様", "旧仕様" }),
            "fields are trimmed; empty and repeated ones are dropped");
        Expect(dictionary.TrySaveGroup(null, ["吸収", "給仕様", "旧仕様", ""]) &&
            Same(dictionary, new[] { "吸収", "給仕様", "旧仕様" }), "three spellings are one group");
        Expect(dictionary.TrySaveGroup(null, ["TCP/IP", "TCP-IP"]) && dictionary.TryRemoveGroup(1), "a spelling may contain a slash");
        Expect(dictionary.TrySaveGroup(null, ["仕様", "使用"]), "a second group");
        Expect(dictionary.FindMatches("今日は晴れです").Count == 0, "text without a saved spelling has no candidates");
        const string text = "旧仕様の仕様と吸収と給仕様";
        var found = dictionary.FindMatches(text);
        Expect(found.Select(m => (m.Start, m.Source)).SequenceEqual(new[] { (0, "旧仕様"), (4, "仕様"), (7, "吸収"), (10, "給仕様") }),
            "every member is found; the longest spelling wins over one inside it");
        Expect(CorrectionDictionary.Compose(text, found, [1, 1, 1, 2]) == "給仕様の使用と給仕様と旧仕様", "each occurrence takes its own choice");
        Expect(CorrectionDictionary.Compose(text, found, [1, 1, 1, -1]) == text &&
               CorrectionDictionary.Compose(text, found, [1, 2, 1, 0]) == text &&
               CorrectionDictionary.Compose(text, found, [1]) == text &&
               CorrectionDictionary.Compose(text, found, null) == text, "invalid replies never partially change the text");
        var reversed = new CorrectionDictionary(Path.Combine(folder, "rules-reversed.json"));
        reversed.TrySaveGroup(null, ["使用", "仕様"]);
        reversed.TrySaveGroup(null, ["旧仕様", "吸収", "給仕様"]);
        Expect(reversed.FindMatches(text).Select(m => (m.Start, m.Source)).SequenceEqual(found.Select(m => (m.Start, m.Source))),
            "overlapping spellings match the same way whatever the group order");
        Expect(dictionary.TrySaveGroup(null, ["九仕様", "旧仕様"]) &&
            Same(dictionary, new[] { "吸収", "給仕様", "旧仕様", "九仕様" }, new[] { "仕様", "使用" }), "a shared spelling joins the earlier group");
        Expect(dictionary.TrySaveGroup(1, ["使用", "仕様", "吸収"]) &&
            Same(dictionary, new[] { "吸収", "給仕様", "旧仕様", "九仕様", "使用", "仕様" }), "editing a group to share a spelling joins both");
        Expect(dictionary.TrySaveGroup(0, ["吸収", "給仕様", "旧仕様"]) && Same(dictionary, new[] { "吸収", "給仕様", "旧仕様" }),
            "editing a group drops the spellings taken out of it");
        Expect(Same(new CorrectionDictionary(path), new[] { "吸収", "給仕様", "旧仕様" }), "groups survive a reload");
        Expect(dictionary.TryRemoveGroup(0) && dictionary.Groups.Count == 0 && new CorrectionDictionary(path).Groups.Count == 0, "a group is removed");
    }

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

    private static async Task TypingAsync(string folder, string models)
    {
        var dictionary = new CorrectionDictionary(Path.Combine(folder, "dictionary.json"));
        Expect(dictionary.TrySaveGroup(null, ["橋", "箸"]) && dictionary.TrySaveGroup(null, ["使用", "仕様"]), "register two groups");
        using var keys = new HotkeyManager();
        using var indicator = new RecordingIndicator();
        var loading = new TaskCompletionSource<SpellingModel?>();
        using var controller = new DictationController(null, null, keys, indicator, new ResultHistory(),
            () => new DesktopSettings(), dictionary, loading.Task);
        async Task<string> Decide(string text)
        {
            var decision = await controller.ChooseSpellingAsync(text, TargetSnapshot.Capture(),
                Task.FromResult<FocusedElementInfo?>(null), CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(2));
            return decision.Failure == null ? decision.Text : throw new Exception(decision.Failure.Reason);
        }
        Expect(await Decide("使用書") == "使用書", "recognition passes through during startup");
        const string kana = "このさきのはしのぶぶんにははしがかかってそのさきにはしやさんがうってます。";
        Expect(await Decide(kana) == kana, "unavailable model preserves kana recognition");
        loading.SetResult(new SpellingModel(models));
        Expect(dictionary.TrySaveGroup(0, ["橋", "端", "箸"]) &&
            await Decide(kana) == "この先の端の部分には橋がかかってその先に箸屋さんが売ってます。",
            "restore kana before matching, including first-use loading within the inference budget");
        Expect(dictionary.TrySaveGroup(0, ["橋", "箸", "はし"]) &&
            await Decide("わたしはしごとをしています。") == "私は仕事をしています。",
            "the reading must not span a word and its particle");
        Expect(dictionary.TrySaveGroup(0, ["橋", "箸"]) &&
            await Decide("あしたのかいぎのしりょうをじゅんびしてください。") == "明日の会議の資料を準備してください。",
            "restore kana even without a registered spelling in the sentence");
        Expect(await Decide("使用書") == "仕様書", "short text needs no confirmation");
        Expect(await Decide("会議です。") == "会議です。", "no match");
        Expect(await Decide("コーデックスすごい。") == "コーデックスすごい。" &&
            dictionary.TryAddEquivalent("コーデックス", "Codex") &&
            await Decide("コーデックスすごい。") == "Codexすごい。" &&
            await Decide("コーデックスというカタカナ語です。") == "コーデックスというカタカナ語です。",
            "registration enables contextual Latin names without forcing a replacement");
        string large = "使用書" + new string('あ', 2100);
        Expect(await Decide(large) == large, "out-of-budget input is preserved");
        const string raw = "じゃあこの使用書を読んで使用した結果のあなたの箸の使い方を橋を渡ったところをね示して。";
        const string expected = "じゃあこの仕様書を読んで使用した結果のあなたの箸の使い方を橋を渡ったところをね示して。";
        string output = Path.Combine(folder, "field.txt");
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
                    child.Refresh();
                    Release(0xFF);
                    NativeMethods.SetForegroundWindow(child.MainWindowHandle);
                }
            }
            if (start == null) throw new Exception("Test window did not come to the foreground");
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
            Expect(await Decide(raw) == expected && !Application.OpenForms.Cast<Form>().Any(f => f.Visible), "all four spellings resolved without a window");
            using var cancellation = new CancellationTokenSource();
            var mixed = controller.ChooseSpellingAsync("製品の使用書を読んでから使用してください。橋を渡った先のお店で橋を使ってうどんを食べた。",
                start, startFocus, cancellation.Token);
            var strip = await GetStrip(mixed);
            Expect(strip.AccessibleName!.Contains("仕様書") && strip.AccessibleName.Contains("箸を使って") &&
                !strip.ContainsFocus, "automatic words are resolved around the close call without activation");
            cancellation.Cancel();
            Expect((await mixed).Failure?.Status == ResultStatus.NotInserted && !strip.Visible, "cancelling dismisses the strip without a send");

            Expect(dictionary.TryAddEquivalent("仕様", "試用") && dictionary.TrySaveGroup(null, ["構成", "校正"]) &&
                dictionary.TrySaveGroup(null, ["制作", "製作"]), "three-way and two independent groups");
            var single = controller.ChooseSpellingAsync("新しい仕様についてお話しします。", start, startFocus, CancellationToken.None);
            strip = await GetStrip(single);
            await Task.Delay(320);
            Expect(!single.IsCompleted && strip.Visible && strip.AccessibleName == "新しい仕様についてお話しします。" &&
                Screen.FromHandle(start.Foreground).WorkingArea.Contains(strip.Bounds),
                "model time limit cannot commit a close call; strip fits on screen");
            if (Environment.GetEnvironmentVariable("KOETYPE_STRIP_SHOT") is string file)
            {
                using var bitmap = new Bitmap(strip.Width, strip.Height);
                strip.DrawToBitmap(bitmap, strip.ClientRectangle);
                bitmap.Save(file, System.Drawing.Imaging.ImageFormat.Png);
            }
            Key(start, Keys.Right);
            for (int i=0; i<30 && !strip.AccessibleName!.Contains("試用"); i++) await Task.Delay(20);
            Expect(strip.AccessibleName!.Contains("試用") && Read(output) == "", "arrow previews the next spelling only");
            Key(start, Keys.Enter);
            var decided = await single.WaitAsync(TimeSpan.FromSeconds(2));
            Expect(decided is ("新しい試用についてお話しします。", null), "Enter chooses the highlighted spelling");

            var pair = controller.ChooseSpellingAsync("明日は構成と図版の制作の日です。", start, startFocus, CancellationToken.None);
            strip = await GetStrip(pair);
            Key(start, Keys.Enter);
            await Task.Delay(120);
            Expect(!pair.IsCompleted && Read(output) == "", "first choice does not insert a partial sentence");
            Rectangle second = strip.Cell(1);
            IntPtr point = (IntPtr)(((second.Top + second.Height / 2) << 16) | (second.Left + second.Width / 2));
            SendMessage(strip.Handle, 0x0201, 1, point);
            SendMessage(strip.Handle, 0x0202, 0, point);
            var (text, failure) = await pair.WaitAsync(TimeSpan.FromSeconds(2));
            Expect(failure == null && text == "明日は校正と図版の制作の日です。", "Enter accepts the first word, click changes only the second");
            Expect(TargetSnapshot.Capture().FocusWindow == start.FocusWindow, "the target kept its focus");
            Expect(Read(output) == string.Empty && !File.Exists(output + ".keys"), "no draft or selection keystrokes leaked to the field");
            int count = 0;
            InsertOutcome outcome = await TextInsertion.RunAsync(text, start, startFocus, 0, CancellationToken.None, () => count++);
            for (int i = 0; i < 40 && Read(output) != text; i++) await Task.Delay(50);
            Expect(outcome.Status == ResultStatus.Inserted && count == 1, "single dispatch: " + outcome.Status + " " + outcome.Reason);
            Expect(Read(output) == text, "the test field holds exactly the chosen text");
            // Exercise the separate permission-notice UI outside the automatic insertion path.
            AccessRecovery(start, text);
            Expect(Read(output) == text, "offering a copy does not paste or retry");
        }
        finally
        {
            File.WriteAllText(output + ".quit", string.Empty);
            if (!child.WaitForExit(5000)) child.Kill();
        }
    }

    private static async Task<SpellingStrip> GetStrip(Task<(string Text, InsertOutcome? Failure)> decision)
    {
        for (int i = 0; i < 80 && !decision.IsCompleted; i++)
        {
            if (Application.OpenForms.OfType<SpellingStrip>().SingleOrDefault() is { Visible: true } strip) return strip;
            await Task.Delay(25);
        }
        throw new Exception(decision.IsCompleted ? "No strip: " + (await decision).Failure?.Reason : "Strip timed out");
    }

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

    private static void Key(TargetSnapshot target, Keys key)
    {
        var now = TargetSnapshot.Capture();
        if (now.ProcessId != target.ProcessId || now.FocusWindow != target.FocusWindow ||
            !Application.OpenForms.OfType<SpellingStrip>().Any(f => f.Visible) || Control.ModifierKeys != Keys.None)
            throw new Exception("Test field not ready for key input");
        var down = new NativeMethods.INPUT { type = NativeMethods.INPUT_KEYBOARD };
        down.U.ki.wVk = (ushort)key;
        var up = down;
        up.U.ki.dwFlags = NativeMethods.KEYEVENTF_KEYUP;
        if (NativeMethods.SendInput(2, [down,up], Marshal.SizeOf<NativeMethods.INPUT>()) != 2)
            throw new Exception("Test key not sent");
    }

    private static string Read(string file)
    {
        try { return File.Exists(file) ? File.ReadAllText(file) : string.Empty; }
        catch (IOException) { return "?"; }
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

    private static class TargetWindow
    {
        public static int Run(string output)
        {
            using var form = new Form { Text = "KoeType direct input test", StartPosition = FormStartPosition.Manual, Location = new Point(120, 120), Size = new Size(520, 160), TopMost = true };
            var box = new TextBox { Dock = DockStyle.Top, Multiline = false };
            form.Controls.Add(box);
            // A periodic rewrite can truncate an unchanged result just as the parent reads it.
            box.TextChanged += (_, _) => File.WriteAllText(output, box.Text);
            box.KeyDown += (_, e) => File.AppendAllText(output + ".keys", e.KeyCode.ToString());
            using var timer = new System.Windows.Forms.Timer { Interval = 50 };
            long started = Environment.TickCount64;
            timer.Tick += (_, _) =>
            {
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
