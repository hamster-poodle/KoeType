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
using KoeType;
using KoeType.Desktop;
using Hamster.Spelling;
using NAudio.Wave;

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
        using var keys = new HotkeyManager();
        using var indicator = new RecordingIndicator();
        var loading = new TaskCompletionSource<SpellingModel?>();
        var history = new ResultHistory();
        var service = new Recording();
        var settings = new DesktopSettings { MuteWhileRecording = false };
        using var controller = new DictationController(service, null, keys, indicator, history,
            () => settings, dictionary, loading.Task);
        keys.DictationPressed += (_, _) => controller.HandleHotkey();
        keys.CancelPressed += (_, _) => controller.Cancel();
        Task<string> Decide(string text, bool japanese = true) => AutomaticSpellingTests.RankAsync(controller, text, japanese);
        Expect(await Decide("使用書") == "使用書", "recognition passes through during startup");
        const string kana = "このさきのはしのぶぶんにははしがかかってそのさきにはしやさんがうってます。";
        Expect(await Decide(kana) == kana, "unavailable model preserves kana recognition");
        loading.SetResult(new SpellingModel(models));
        string heard = "震度モデルと地震の震度です。";
        string dictated = await Decide(heard);
        Expect(dictated == "深度モデルと地震の震度です。", $"empty dictionary: {heard} → {dictated}");
        foreach (var (input, expectedText) in new[] {
            ("震度モデルを使います。", "深度モデルを使います。"),
            ("画像から震度を推定します。", "画像から深度を推定します。"),
            ("学習の震度を確認する。", "学習の進度を確認する。"),
            ("地震の深度を測る。", "地震の震度を測る。"),
            ("地震の震度モデルです。", "地震の震度モデルです。"),
            ("震度モデルと地震の震度と学習の震度。", "深度モデルと地震の震度と学習の進度。"),
            ("GitHub 123 😀 震度モデルです。", "GitHub 123 😀 深度モデルです。"),
            ("橋を渡り、橋でご飯を食べる。", "橋を渡り、箸でご飯を食べる。"),
            ("食事に橋を使う。", "食事に箸を使う。"),
            ("この先の端の部分には橋がかかってその先に箸屋さんが売ってます。",
                "この先の端の部分には橋がかかってその先に箸屋さんが売ってます。"),
            ("雨をなめて、雨が降る。", "飴をなめて、雨が降る。"),
            ("神に文字を書く。", "紙に文字を書く。"),
            ("橋がかかっている。", "橋がかかっている。"),
            ("新しい制度を作る。", "新しい制度を作る。"),
            ("青井さんのGitHub IDはA_07です。", "青井さんのGitHub IDはA_07です。"),
            ("学習の進路を確認する。", "学習の進路を確認する。")
        })
        {
            string result = await Decide(input);
            Expect(result == expectedText, $"automatic dictation: {input} → {result}");
        }
        Expect(await Decide("震度モデル。") == "深度モデル。" &&
            await Decide("震度モデル。", japanese: false) == "震度モデル。" &&
            dictionary.Entries.Count == 0 && !File.Exists(Path.Combine(folder, "dictionary.json")),
            "only Japanese ranking uses Windows readings; ranking does not add dictionary entries");
        Expect(dictionary.TrySaveGroup(null, ["橋", "箸"]) && dictionary.TrySaveGroup(null, ["使用", "仕様"]), "register two groups");
        Expect(dictionary.TrySaveGroup(0, ["橋", "端", "箸"]) &&
            await Decide(kana) == "この先の端の部分には橋がかかってその先に箸屋さんが売ってます。",
            "restore kana before matching on first use");
        await AutomaticSpellingTests.RunAsync(controller, Expect);
        Expect(dictionary.TrySaveGroup(0, ["橋", "箸", "はし"]) &&
            await Decide("わたしはしごとをしています。") == "私は仕事をしています。",
            "the reading must not span a word and its particle");
        Expect(dictionary.TrySaveGroup(0, ["橋", "箸"]) &&
            await Decide("あしたのかいぎのしりょうをじゅんびしてください。") == "明日の会議の資料を準備してください。",
            "restore kana even without a registered spelling in the sentence");
        Expect(await Decide("使用書") == "仕様書", "short text ranks the registered spelling first");
        Expect(await Decide("会議です。") == "会議です。", "no match");
        Expect(await Decide("コーデックスすごい。") == "コーデックスすごい。" &&
            dictionary.TryAddEquivalent("コーデックス", "Codex") &&
            await Decide("コーデックスすごい。") == "Codexすごい。" &&
            await Decide("コーデックスというカタカナ語です。") == "コーデックスというカタカナ語です。",
            "registration enables contextual Latin names without forcing a replacement");
        var typed = new CorrectionDictionary(Path.Combine(folder, "dictionary.json"));
        typed.Replace(typed.Entries.Where(g => !g.Forms.Contains("Codex"))
            .Append(new(["コーデックス", "codex"], "こーでっくす")));
        Expect(await Decide("コーデックスすごい。") == "codexすごい。",
            "a change in the typing editor applies on the next dictation");
        Expect(typed.TryLearn([new("しんど", "震度", "深度"), new("あおい", "青い", "葵")]) &&
            await Decide(heard) == dictated && dictionary.Entries.Any(g =>
                g.Readings is ["しんど"] && g.Forms is ["震度", "深度"]) &&
            await Decide("青い花。") == "青い花。" &&
            await Decide("震度モデルと地震の震度") == "深度モデルと地震の震度" &&
            await Decide("学習の深度を確認する。") == "学習の進度を確認する。" &&
            await Decide("橋を渡り、橋でご飯を食べる。") == "橋を渡り、箸でご飯を食べる。" &&
            await Decide("地震の震度は五です。") == "地震の震度は五です。",
            "confirmed typing changes reach a running dictation session without forcing the last spelling");
        typed.Refresh();
        typed.Replace([..typed.Entries, new(["DepthNet"], "しんどもでる"), new(["なんでやねん！"], "なんでやねん")]);
        Expect(await Decide("震度モデルを使います。") == "DepthNetを使います。" &&
            await Decide("それはなんでやねん") == "それはなんでやねん！",
            "fixed technical and dialect readings from typing take precedence over shorter alternatives");
        string large = "使用書" + new string('あ', 2100);
        Expect(await Decide(large) == large, "out-of-budget input is preserved");
        const string raw = "じゃあこの使用書を読んで使用した結果のあなたの箸の使い方を橋を渡ったところをね示して。";
        const string expected = "じゃあこの仕様書を読んで使用した結果のあなたの箸の使い方を橋を渡ったところをね示して。";
        string output = Path.Combine(folder, "field.txt");
        if (!Available(Keys.Escape) || !Available(Keys.Space))
            throw new Exception("Another recording or shortcut is active; the test cannot own the review keys");
        using Process child = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, $"--target \"{output}\"") { UseShellExecute = false })!;
        NativeMethods.AllowSetForegroundWindow(child.Id);
        try
        {
            TargetSnapshot? start = null;
            for (int i = 0; i < 100 && start == null; i++)
            {
                await Task.Delay(100);
                TargetSnapshot now = TargetSnapshot.Capture();
                // During startup the form can have focus before Shown selects
                // the actual editor. Bind the test to that specific field.
                if (now.ProcessId == (uint)child.Id && long.TryParse(Read(output + ".ready"), out var field) &&
                    now.FocusWindow == (IntPtr)field && EditControlInsertion.IsStandardEdit(now.FocusWindow)) start = now;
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
            Expect(await Decide(raw) == expected, "initial rankings for all four spellings");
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
            await Navigate(start, strip, "仕様");
            Key(start, Keys.Down);
            for (int i=0; i<30 && !strip.AccessibleName!.Contains("試用"); i++) await Task.Delay(20);
            Expect(strip.AccessibleName!.Contains("試用") && Read(output) == "", "arrow previews the next spelling only");
            Key(start, Keys.Enter);
            var decided = await single.WaitAsync(TimeSpan.FromSeconds(2));
            Expect(decided is { Text: "新しい試用についてお話しします。", Failure: null, Corrections: [{ Before: "仕様", After: "試用" }] },
                "Enter chooses the highlighted spelling");

            var pair = controller.ChooseSpellingAsync("明日は構成と図版の制作の日です。", start, startFocus, CancellationToken.None);
            strip = await GetStrip(pair);
            Expect(strip.AccessibleDescription == "明日", "review starts at the first word even when confident");
            Key(start, Keys.Right);
            await Until(() => strip.AccessibleDescription == "校正", "move to the first close call");
            Key(start, Keys.Right);
            await Until(() => strip.AccessibleDescription == "図版", "include the confident word between close calls");
            Key(start, Keys.Left);
            await Until(() => strip.AccessibleDescription == "校正", "move back to the edited span");
            await Navigate(start, strip, "製作");
            Expect(!pair.IsCompleted && Read(output) == "", "moving to another word does not insert a partial sentence");
            Rectangle second = strip.Cell(1);
            IntPtr point = (IntPtr)(((second.Top + second.Height / 2) << 16) | (second.Left + second.Width / 2));
            SendMessage(strip.Handle, 0x0201, 1, point);
            SendMessage(strip.Handle, 0x0202, 0, point);
            await Task.Delay(150);
            Expect(!pair.IsCompleted && strip.Visible && strip.AccessibleName == "明日は校正と図版のセイサクの日です。" &&
                Read(output) == "", "click previews the second cell and waits for Enter");
            Key(start, Keys.Enter);
            var (text, failure, corrections) = await pair.WaitAsync(TimeSpan.FromSeconds(2));
            Expect(failure == null && text == "明日は校正と図版のセイサクの日です。" &&
                corrections is [{ Reading: "せいさく", Before: "製作", After: "セイサク" }],
                "Enter confirms only the clicked change");
            Expect(TargetSnapshot.Capture().FocusWindow == start.FocusWindow, "the target kept its focus");
            Expect(Read(output) == string.Empty && !File.Exists(output + ".keys"), "no draft or selection keystrokes leaked to the field");
            int count = 0;
            InsertOutcome outcome = await TextInsertion.RunAsync(text, start, startFocus, 0, CancellationToken.None, () => count++);
            for (int i = 0; i < 40 && Read(output) != text; i++) await Task.Delay(50);
            Expect(outcome.Status == ResultStatus.Inserted && count == 1, "single dispatch: " + outcome.Status + " " + outcome.Reason);
            Expect(Read(output) == text, "the test field holds exactly the chosen text");
            // Exercise the separate permission-notice UI after confirmed insertion.
            AccessRecovery(start, text);
            Expect(Read(output) == text, "offering a copy does not paste or retry");
            dictionary.Replace([]);
            // Exercise the real global shortcut without taking over the resident app's Copilot key.
            if (!keys.TrySetDictationHotkey(new(HotkeyModifiers.None, Keys.F24)))
                throw new Exception("Could not register the test recording key");
            await ReviewAsync(controller, service, settings, history, start, output, text, models, folder);
        }
        finally
        {
            File.WriteAllText(output + ".quit", string.Empty);
            if (!child.WaitForExit(5000)) child.Kill();
        }
    }

    // Run the real recording lifecycle with a controlled audio source. Only the
    // microphone and (for the synthetic cases) the speech decoder are fixtures.
    private sealed class Microphone(byte[] samples) : IWaveIn
    {
        public WaveFormat WaveFormat { get; set; } = new(16000, 16, 1);
        public event EventHandler<WaveInEventArgs>? DataAvailable;
        public event EventHandler<StoppedEventArgs>? RecordingStopped;
        public void StartRecording() => DataAvailable?.Invoke(this, new WaveInEventArgs(samples, samples.Length));
        public void StopRecording() => Task.Run(() => RecordingStopped?.Invoke(this, new StoppedEventArgs()));
        public void Dispose() { }
    }

    private sealed class Recording : IDictationService
    {
        public IReadOnlySet<string> SpeechLanguages { get; } = new HashSet<string> { "ja", "en" };
        public IReadOnlyList<string> Engines => ["cohere"];
        public byte[] Samples = Enumerable.Repeat((byte)32, 32000).ToArray();
        public Func<float[], CancellationToken, string> Decode = (_, _) => "震度モデルと地震の震度です。";
        public DictationCapture Start(string? language, bool mute) => new(new Microphone(Samples), Decode);
    }

    private static async Task Until(Func<bool> condition, string description)
    {
        for (int i = 0; i < 200; i++)
        {
            if (condition()) return;
            await Task.Delay(15);
        }
        throw new Exception("Timed out: " + description);
    }

    private static async Task Navigate(TargetSnapshot start, SpellingStrip strip, string word)
    {
        var seen = new HashSet<string?>();
        while (strip.AccessibleDescription != word)
        {
            string? current = strip.AccessibleDescription;
            if (!seen.Add(current)) throw new Exception("Missing review word: " + word);
            Key(start, Keys.Right);
            await Until(() => strip.AccessibleDescription != current, "next word after " + current);
        }
    }

    private static async Task ReviewAsync(DictationController controller, Recording service, DesktopSettings settings,
        ResultHistory history, TargetSnapshot start, string output, string committed, string models, string folder)
    {
        SpellingStrip? VisibleStrip() => Application.OpenForms.OfType<SpellingStrip>().SingleOrDefault(s => s.Visible);
        async Task<SpellingStrip> Open(string? transcript, bool hold = false)
        {
            if (transcript != null) service.Decode = (_, _) => transcript;
            if (!Available(Keys.Escape)) throw new Exception("Esc is already in use by another session");
            Key(start, Keys.F24, duringRecording: true, hold: hold);
            try
            {
                await Until(() => controller.Phase == DictationPhase.Recording, "first recording key starts recording");
                if (hold) await Task.Delay(650);
            }
            finally { if (hold) Release((int)Keys.F24); }
            if (hold)
            {
                await Task.Delay(150);
                Expect(controller.Phase == DictationPhase.Recording && VisibleStrip() == null,
                    "releasing a long press keeps recording");
                Key(start, Keys.Space, duringRecording: true);
                await Until(() => Read(output + ".keys") == "Space", "ordinary Space reaches the test field while recording");
                File.Delete(output + ".keys");
                committed += " ";
                await Until(() => Read(output) == committed, "ordinary Space entered by the user");
                Expect(controller.Phase == DictationPhase.Recording && VisibleStrip() == null,
                    "Space does not stop recording");
            }
            Expect(Available(Keys.Space) && Available(Keys.Enter), "recording leaves Space and Enter available");
            Key(start, Keys.F24, duringRecording: true);
            await Until(() => controller.Phase != DictationPhase.Recording, "second recording key stops recording");
            for (int i = 0; i < 400 && controller.Phase != DictationPhase.Idle; i++)
            {
                if (VisibleStrip() is { } open) return open;
                await Task.Delay(25);
            }
            var now = TargetSnapshot.Capture();
            throw new Exception($"No review after second press: {controller.Phase} {controller.LastNotice} {history.Latest?.Text}; " +
                $"same window={start.Foreground == now.Foreground}, same field={start.FocusWindow == now.FocusWindow}, menu={now.InMenu}");
        }
        async Task Press(Keys key, string selected)
        {
            Key(start, key);
            await Until(() => VisibleStrip()?.AccessibleDescription == selected, $"{key} → {selected}");
        }
        async Task Choose(string word)
        {
            var seen = new HashSet<string?>();
            while (VisibleStrip()?.AccessibleDescription is { } current && current != word)
            {
                if (!seen.Add(current)) throw new Exception("Missing candidate: " + word + " in " + string.Join(", ", seen));
                Key(start, Keys.Space);
                await Until(() => VisibleStrip()?.AccessibleDescription != current, "next candidate from " + current);
            }
        }
        async Task Finish(string? expected)
        {
            Expect(VisibleStrip() is { ContainsFocus: false } open && (expected == null || open.AccessibleName == expected) &&
                Read(output) == committed && !File.Exists(output + ".keys") && !Available(Keys.Enter),
                "review keeps the entire draft out of the target until confirmation");
            Key(start, expected == null ? Keys.Escape : Keys.Enter);
            await Until(() => controller.Phase == DictationPhase.Idle, "end of dictation");
            committed += expected;
            Expect((expected == null ? history.Latest?.Status == ResultStatus.NotInserted :
                history.Latest?.Status == ResultStatus.Inserted && history.Latest.Text == expected) &&
                VisibleStrip() == null && Read(output) == committed && !File.Exists(output + ".keys") &&
                Available(Keys.Space) && Available(Keys.Enter),
                (expected == null ? "Esc cancels" : "one Enter inserts once: " + expected) + "; no selection keys reach the field");
        }
        async Task Confirm(string? transcript, string expected, bool hold = false)
        {
            var review = await Open(transcript, hold);
            await Task.Delay(500);
            Expect(review.Visible && review.AccessibleName == expected && TargetSnapshot.Capture().FocusWindow == start.FocusWindow,
                "full preview waits for Enter: " + expected);
            await Finish(expected);
        }

        string? pcm = Environment.GetEnvironmentVariable("KOETYPE_DEPTH_PCM");
        using var recognizer = pcm == null ? null : new MultilingualRecognizer(
            Path.GetFullPath(Path.Combine(models, "..", "native")), Path.GetFullPath(models));
        if (recognizer != null)
        {
            service.Samples = File.ReadAllBytes(pcm!);
            service.Decode = (samples, token) => recognizer.Transcribe(samples, new RecordingLanguage(), token);
        }
        await Confirm(null, "深度モデルと地震の震度です。");
        const string clear = "日本の実質賃金について教えてください。";
        await Confirm(clear, clear, hold: true);
        await Confirm("実質、日本。", "実質、日本。");
        const string mixed = "日本。新しい仕様についてお話しします。実質。";
        var strip = await Open(mixed);
        Key(start, Keys.F24);
        await Task.Delay(150);
        Expect(strip.AccessibleDescription == "日本" && strip.AccessibleName == mixed && Read(output) == committed,
            "the first confident word is selectable alongside uncertain homophones");
        Expect(strip.Visible && controller.Phase == DictationPhase.Inserting && !File.Exists(output + ".keys"),
            "another recording key during review cannot confirm or restart dictation");
        await Press(Keys.Left, "実質");
        await Press(Keys.Right, "日本");
        await Navigate(start, strip, "仕様");
        await Press(Keys.Space, "使用");
        Expect(strip.AccessibleName == mixed.Replace("仕様", "使用"), "Space advances the active word's candidate");
        if (Environment.GetEnvironmentVariable("KOETYPE_STRIP_SHOT") is string file)
        {
            using var bitmap = new Bitmap(strip.Width, strip.Height);
            strip.DrawToBitmap(bitmap, strip.ClientRectangle);
            bitmap.Save(file, System.Drawing.Imaging.ImageFormat.Png);
        }
        await Finish(mixed.Replace("仕様", "使用"));
        var typed = new CorrectionDictionary(Path.Combine(folder, "dictionary.json"));
        Expect(typed.Entries.Count == 1 && typed.Index.Candidates("しよう", "仕様") is ["仕様", "使用"],
            "only the confirmed correction is learned");
        typed.Replace([]);
        strip = await Open("震度モデルと地震の震度です。");
        await Task.Delay(500);
        Expect(strip.AccessibleName == "深度モデルと地震の震度です。" && strip.AccessibleDescription == "深度" &&
            strip.Visible && !strip.ContainsFocus && Read(output) == committed && controller.Dictionary.Entries.Count == 0,
            $"review includes confident AI decisions: {strip.AccessibleName}");
        await Press(Keys.Up, "シンド");
        await Press(Keys.Up, "しんど");
        await Press(Keys.Down, "シンド");
        await Press(Keys.Down, "深度");
        await Press(Keys.Right, "モデル");
        await Press(Keys.Up, "もでる");
        await Press(Keys.Down, "モデル");
        await Press(Keys.Left, "深度");
        await Choose("進度");
        await Press(Keys.Left, "震度");
        await Press(Keys.Up, "シンド");
        await Press(Keys.Down, "震度");
        await Press(Keys.Right, "進度");
        Expect(strip.AccessibleName == "進度モデルと地震の震度です。" && controller.Dictionary.Entries.Count == 0,
            "same readings are independent; scrolling back retains the edit; no preview is learned");
        await Finish("進度モデルと地震の震度です。");
        typed.Refresh();
        Expect(typed.Index.Candidates("しんど", "震度") is ["深度", "進度"],
            "shared typing lookup gets the displayed AI choice and final spelling, not the raw recognition");

        settings.SpeechLanguage = "ja";
        strip = await Open("新しい仕様についてお話しします。");
        await Navigate(start, strip, "仕様");
        await Finish(null);
        strip = await Open("橋と橋。");
        await Press(Keys.Shift | Keys.Space, "ハシ");
        await Press(Keys.Up, "はし");
        await Press(Keys.Right, "橋");
        await Choose("箸");
        await Press(Keys.Left, "はし");
        Expect(strip.AccessibleName == "はしと箸。" && Read(output) == committed, "manual review allows independent edits of both words");
        await Finish("はしと箸。");
        typed.Refresh();
        Expect(typed.Index.Candidates("はし", "橋") is ["橋", "はし", "箸"], "both corrections saved together without an intermediate spelling");

        strip = await Open("紙。");
        await Press(Keys.Left, "カミ");
        await Press(Keys.Right, "紙");
        await Choose("神");
        await Finish(null);
        Expect(history.Latest?.Text == "紙。" && controller.Dictionary.Entries.Count == 2,
            "single kanji offers homophones; Esc preserves the recognition without learning");

        await Open("紙。");
        await Choose("神");
        // Make the isolated edit read-only *after* the preview, before Enter.
        if (SendMessage(start.FocusWindow, 0x00CF, 1, 0) == 0) throw new Exception("EM_SETREADONLY failed");
        try
        {
            Key(start, Keys.Enter);
            await Until(() => controller.Phase == DictationPhase.Idle, "refused confirmation");
            typed.Refresh();
            Expect(history.Latest is { Status: ResultStatus.NotInserted, Text: "神。" } &&
                Read(output) == committed && typed.Entries.Count == 2, "refused insertion cannot teach a correction");
        }
        finally { SendMessage(start.FocusWindow, 0x00CF, 0, 0); }

        strip = await Open("GitHub 123 😀 紙に文字を書く。");
        await Press(Keys.Left, "書く");
        await Choose("描く");
        Expect(strip.AccessibleName == "GitHub 123 😀 紙に文字を描く。", "inflection stays with its stem; mixed scripts and punctuation stay untouched");
        await Finish(null);

        var previous = typed.Entries;
        string longAlias = new('長', 40);
        typed.Replace([..previous, new(["画像用モデル", "VisionEngine", longAlias], "がぞうもでる"), new(["E-Sensor"], "じしん")]);
        strip = await Open("画像モデルと地震の震度。");
        Expect(strip.AccessibleDescription == "画像モデル" && strip.ClientRectangle.Contains(strip.Cell(2)),
            "a long alias leaves room for both kana and the initial compound");
        await Press(Keys.Up, "ガゾウモデル");
        await Press(Keys.Up, "がぞうもでる");
        await Press(Keys.Down, "ガゾウモデル");
        await Press(Keys.Down, "画像モデル");
        await Press(Keys.Down, "画像用モデル");
        await Press(Keys.Right, "震度");
        await Press(Keys.Left, "画像用モデル");
        await Press(Keys.Up, "画像モデル");
        await Finish("画像モデルとE-Sensorの震度。");
        typed.Refresh();
        Expect(typed.Index.Candidates("じしん", "地震") is ["E-Sensor"] &&
            typed.Index.Candidates("がぞうもでる", "画像モデル") is ["画像用モデル", "VisionEngine", var last] && last == longAlias,
            "phonetic compound spans multiple nouns; fixed term skipped; reverted choice is not learned");
        typed.Replace(previous);

        await Confirm("単語をそのまま入力する。", "単語をそのまま入力する。");
        Expect(controller.Dictionary.Entries.Count == 2, "confirming unchanged text does not learn");

        const int otherShortcut = 0x4721;
        if (!NativeMethods.RegisterHotKey(IntPtr.Zero, otherShortcut, NativeMethods.MOD_NOREPEAT, (uint)Keys.Enter))
            throw new Exception("Could not reserve Enter for the shortcut conflict test");
        try
        {
            service.Decode = (_, _) => clear;
            controller.HandleHotkey();
            controller.HandleHotkey();
            await Until(() => controller.Phase == DictationPhase.Idle, "Enter unavailable");
            Expect(history.Latest is { Status: ResultStatus.NotInserted, Text: clear } &&
                Read(output) == committed && VisibleStrip() == null && Available(Keys.Space) && !Available(Keys.Enter),
                "a conflicting Enter keeps the transcript and the other shortcut without automatic insertion");
        }
        finally { NativeMethods.UnregisterHotKey(IntPtr.Zero, otherShortcut); }

        foreach (var (language, transcript) in new[] { ("en", "Tokyo 東京"), ("auto", "Please open the window."), ("auto", "中文输入，震度模型。") })
        {
            settings.SpeechLanguage = language;
            await Confirm(transcript, transcript);
        }
        settings.SpeechLanguage = "auto";
        await Open("橋。");
        await Press(Keys.Up, "ハシ");
        await Finish(null);

        using (var coldKeys = new HotkeyManager())
        using (var coldMark = new RecordingIndicator())
        using (var cold = new DictationController(service, null, coldKeys, coldMark, new ResultHistory(),
            () => settings, controller.Dictionary, Task.FromResult<SpellingModel?>(null)))
        {
            coldKeys.CancelPressed += (_, _) => cold.Cancel();
            service.Decode = (_, _) => "紙と雨。";
            cold.HandleHotkey();
            cold.HandleHotkey();
            await Until(() => VisibleStrip()?.AccessibleDescription == "紙", "manual review with no scoring model");
            Key(start, Keys.Right);
            Key(start, Keys.Up);
            await Until(() => VisibleStrip()?.AccessibleName == "紙とアメ。", "rapid navigation during a fresh lookup");
            Key(start, Keys.Escape);
            await Until(() => cold.Phase == DictationPhase.Idle, "cancel before model readiness");
            Expect(Read(output) == committed && !File.Exists(output + ".keys"),
                "keyboard review works before model readiness; queued navigation stays ordered");
        }

        // The user can move to another field during decoding and come back
        // before the result arrives. A lost review must not become auto-input.
        using (var resume = new ManualResetEventSlim())
        {
            service.Decode = (_, token) => { resume.Wait(TimeSpan.FromSeconds(3), token); return "紙。"; };
            controller.HandleHotkey();
            controller.HandleHotkey();
            await Until(() => controller.Phase == DictationPhase.Transcribing, "start processing for review");
            Expect(!Available(Keys.Enter) && !Available(Keys.Left) && !Available(Keys.Space),
                "ordinary stop reserves the review keys before recognition finishes");
            Key(start, Keys.Enter, duringRecording: true);
            File.WriteAllText(output + ".switch", "");
            await Until(() => TargetSnapshot.Capture().FocusWindow != start.FocusWindow && Available(Keys.Enter),
                "moving during recognition releases Enter");
            File.Delete(output + ".switch");
            File.WriteAllText(output + ".return", "");
            await Until(() => TargetSnapshot.Capture().FocusWindow == start.FocusWindow, "return to original field");
            resume.Set();
            await Until(() => controller.Phase == DictationPhase.Idle, "discard late review");
            Expect(history.Latest is { Status: ResultStatus.NotInserted, Text: "紙。" } &&
                Read(output) == committed && Read(output + ".other") == "" && !File.Exists(output + ".keys"),
                "focus change during recognition cancels review even after returning to the original field");
        }

        using var release = new ManualResetEventSlim();
        service.Decode = (_, token) => { release.Wait(TimeSpan.FromSeconds(3), token); return "青井さんと連絡する。"; };
        controller.HandleHotkey();
        controller.HandleHotkey();
        Key(start, Keys.Space, duringRecording: true);
        await Task.Delay(60);
        Key(start, Keys.Enter, duringRecording: true);
        release.Set();
        await Until(() => VisibleStrip()?.AccessibleDescription == "青井", "early Space and Enter leave the first candidate unchanged");
        await Choose("葵");
        Expect(VisibleStrip()?.AccessibleName == "葵さんと連絡する。" && !File.Exists(output + ".keys"),
            "an early Enter cannot send or commit unseen text; proper names keep their suffix");
        File.WriteAllText(output + ".switch", "");
        await Until(() => controller.Phase == DictationPhase.Idle, "target switch releases the keys");
        typed.Refresh();
        Expect(history.Latest?.Status == ResultStatus.NotInserted && Read(output) == committed &&
            Read(output + ".other") == "" && VisibleStrip() == null && typed.Entries.Count == 2 &&
            new[] { Keys.Space, Keys.Left, Keys.Right, Keys.Up, Keys.Down, Keys.Enter, Keys.Escape }.All(Available),
            "focus change abandons insertion and learning and releases all review keys");
    }

    private static bool Available(Keys key)
    {
        const int probe = 0x4720;
        if (!NativeMethods.RegisterHotKey(IntPtr.Zero, probe, NativeMethods.MOD_NOREPEAT, (uint)key)) return false;
        return NativeMethods.UnregisterHotKey(IntPtr.Zero, probe);
    }

    private static async Task<SpellingStrip> GetStrip(Task<SpellingDecision> decision)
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

    private static void Key(TargetSnapshot target, Keys key, bool duringRecording = false, bool hold = false)
    {
        var now = TargetSnapshot.Capture();
        if (now.ProcessId != target.ProcessId || now.FocusWindow != target.FocusWindow ||
            (!duringRecording && !Application.OpenForms.OfType<SpellingStrip>().Any(f => f.Visible)) || Control.ModifierKeys != Keys.None)
            throw new Exception("Test field not ready for key input");
        var down = new NativeMethods.INPUT { type = NativeMethods.INPUT_KEYBOARD };
        down.U.ki.wVk = (ushort)(key & Keys.KeyCode);
        var up = down;
        up.U.ki.dwFlags = NativeMethods.KEYEVENTF_KEYUP;
        var shift = down;
        shift.U.ki.wVk = (ushort)Keys.ShiftKey;
        var release = shift;
        release.U.ki.dwFlags = NativeMethods.KEYEVENTF_KEYUP;
        NativeMethods.INPUT[] inputs = hold ? [down] : key.HasFlag(Keys.Shift) ? [shift, down, up, release] : [down, up];
        if (NativeMethods.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<NativeMethods.INPUT>()) != inputs.Length)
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
            var other = new TextBox { Dock = DockStyle.Bottom };
            form.Controls.Add(other);
            other.TextChanged += (_, _) => File.WriteAllText(output + ".other", other.Text);
            // A periodic rewrite can truncate an unchanged result just as the parent reads it.
            box.TextChanged += (_, _) => File.WriteAllText(output, box.Text);
            // Shift itself is a modifier; the Space in Shift+Space must be intercepted.
            box.KeyDown += (_, e) =>
            {
                if (e.KeyCode != Keys.ShiftKey) File.AppendAllText(output + ".keys", e.KeyCode.ToString());
            };
            using var timer = new System.Windows.Forms.Timer { Interval = 50 };
            long started = Environment.TickCount64;
            timer.Tick += (_, _) =>
            {
                if (File.Exists(output + ".switch")) other.Focus();
                if (File.Exists(output + ".return"))
                {
                    File.Delete(output + ".return");
                    box.Focus();
                }
                if (File.Exists(output + ".quit") || Environment.TickCount64 - started > 60000) form.Close();
            };
            form.Shown += (_, _) =>
            {
                form.Activate();
                NativeMethods.SetForegroundWindow(form.Handle);
                box.Focus();
                File.WriteAllText(output + ".ready", box.Handle.ToString());
                timer.Start();
            };
            Application.Run(form);
            return 0;
        }
    }
}
