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

// Only the dedicated child processes' plain text fields receive input.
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
            Updates(folder);
            Legacy(folder);
            Rules(folder);
            using var context = new ApplicationContext();
            using var start = new System.Windows.Forms.Timer { Interval = 1 };
            start.Tick += async (_, _) =>
            {
                start.Stop();
                try
                {
                    await WithTarget(Path.Combine(folder, "position.txt"), start => RecordingPositionAsync(folder, start));
                    await TypingAsync(folder, args[0]);
                }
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

    private static void Updates(string folder)
    {
        string cache = Directory.CreateDirectory(Path.Combine(folder, "updates")).FullName;
        using var http = new System.Net.Http.HttpClient();
        var checks = new Hamster.WindowsUpdates("KoeType", "1.0.1-beta.13", folder, cache, http);
        using var menu = new UpdatesMenu(checks);
        menu.RefreshItems();
        var items = menu.DropDownItems.OfType<ToolStripMenuItem>().ToArray();
        Expect(menu.Text == "更新" && !items[0].Available && items[1].Text == "更新を確認" && items[2].Checked,
            "tray offers manual and automatic checks without a release link before detection");
        items[2].PerformClick();
        menu.RefreshItems();
        Expect(!checks.Automatic && !items[2].Checked, "automatic update toggle disables checks");
        File.WriteAllText(Path.Combine(cache, "windows-updates.json"),
            """{"KoeType":"1.0.1-beta.14","HamType":"0.1.0-preview.17","Bundle":"KoeType"}""");
        menu.RefreshItems();
        Expect(menu.Text?.Contains("KoeType 1.0.1 Beta 14") == true && items[0].Available && items[0].Text == "配布ページを開く",
            "missed update remains accessible in the tray");
        UiLanguage.Apply("en");
        menu.RefreshItems();
        Expect(items[0].Text == "Open release page" && items[1].Text == "Check for updates", "update menu changes language");
        UiLanguage.Apply("ja");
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
        foreach (var (spoken, expected) in new[]
        {
            ("かっこ 4.5", "（4.5）"), ("カッコ、４．５０。", "（4.50）"),
            ("まるかっこ 12", "（12）"), ("丸括弧4.5。", "（4.5）"),
            ("評価は括弧4.5です。", "評価は（4.5）です。"),
            ("かっこ4.5かっこ閉じ。", "（4.5）"), ("括弧四点五。", "（4.5）"),
            ("かっこゼロ点五。", "（0.5）"), ("括弧十二。", "（12）"),
            ("括弧百二十三", "（123）"), ("かっこよんてんご。", "（4.5）"),
            ("かっこ4点5について", "（4.5）について"), ("括弧一覧", "括弧一覧"),
            ("かっこいい4.5", "かっこいい4.5"), ("過去4.5年", "過去4.5年"),
            ("かっこを付けて", "かっこを付けて"), ("4.5。", "4.5。"),
            ("評価は4.5です。", "評価は4.5です。"), ("（4.5）", "（4.5）"),
            ("かぎかっこ4.5", "「4.5」"), ("かっこ1,234", "（1,234）"),
            ("二重かぎ括弧、４．５。", "『4.5』"), ("すみつきかっこ4.5です。", "【4.5】です。"),
            ("鍵括弧1,234.50", "「1,234.50」"), ("まるかっこ2026/12/27", "（2026/12/27）"),
            ("かっこ1,23", "かっこ1,23"), ("かっこ1,2,3", "かっこ1,2,3"),
            ("1カンマ234。", "1,234"), ("1 コンマ 234 コンマ 567。", "1,234,567"),
            ("1、緩和、234。", "1,234"), ("規制を緩和する", "規制を緩和する"),
            ("段階1緩和234例", "段階1緩和234例"), ("区切りはカンマです。", "区切りはカンマです。"),
            ("合計は1、カンマ、234円です。", "合計は1,234円です。"), ("合計は1234円です。", "合計は1234円です。"),
            ("2026 スラッシュ12 スラッシュ27。", "2026/12/27"), ("締切は12すらっしゅ27です。", "締切は12/27です。"),
            ("かっこ1カンマ234。", "（1,234）"), ("かっこ2026スラッシュ12スラッシュ27", "（2026/12/27）"),
            ("４ ドット ５０。", "4.50"), ("1、2、3。", "1、2、3。"), ("2026年12月27日。", "2026年12月27日。"),
            ("かっこ4.5.1", "かっこ4.5.1"), ("かっこ4点です。", "（4）点です。")
        })
            Expect(SpokenNumbers.Format(spoken) == expected, $"spoken numbers: {spoken} → {expected}");

        Expect(SpokenNumbers.Choices("4.5") is ["4.5", "（4.5）", "「4.5」", "『4.5』", "【4.5】"] &&
            SpokenNumbers.Choices("「4.5」") is ["「4.5」", "『4.5』", "【4.5】", "（4.5）", "4.5"],
            "numeric candidates preserve the value and cycle both brackets together");
        Expect(SpokenNumbers.Choices("1234567.80") is [_, "1,234,567.80", ..] &&
            SpokenNumbers.Choices("1,234") is [_, "1234", ..] &&
            SpokenNumbers.Choices("0012") is [_, "（0012）", ..] &&
            SpokenNumbers.Choices("2026/01/02") is [_, "2026年01月02日"],
            "numeric candidates preserve leading and trailing zeros");
        foreach (string ordinary in new[] { "4.5です。", "1、2、3", "1,2,3", "4.5.1", "https://example.com/4.5", "（4.5」" })
            Expect(SpokenNumbers.Choices(ordinary) == null, "leave regular speech alone: " + ordinary);

        foreach (int dpi in new[] { 96, 120, 144, 192 })
        {
            int Px(int n) => (int)Math.Round(n * dpi / 96d);
            var area = new Rectangle(-1920, -150, 1920, 1080);
            var size = new Size(Px(380), Px(41) + 7 * Px(34) + 2 * Px(5));
            var top = new Rectangle(area.Left, area.Top, 1, Px(20));
            var bottom = new Rectangle(area.Right - 1, area.Bottom - Px(20), 1, Px(20));
            var below = SpellingStrip.Place(area, top, size, Px(3), Px(6));
            var above = SpellingStrip.Place(area, bottom, size, 0, Px(6));
            Expect(area.Contains(below) && area.Contains(above) && below.Top > top.Bottom && above.Bottom < bottom.Top,
                $"candidate window fits both monitor edges at {dpi} dpi");
        }
        Expect(ConversionNavigation.FirstRow(6, 17) == 0 && ConversionNavigation.FirstRow(7, 17) == 7 &&
            ConversionNavigation.FirstRow(16, 17) == 10 && ConversionNavigation.FirstRow(4, 5) == 0,
            "seven-row candidate pages keep the last page full");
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
        Expect(Check(normal, normal) is { OfferCopy: true, Status: ResultStatus.NotInserted } &&
            TargetGuard.CheckField(IntPtr.Zero, null, field, normal, normal, normal) is { OfferCopy: true } &&
            TargetGuard.CheckField(IntPtr.Zero, field, null, normal, normal, normal) is { OfferCopy: true } &&
            Check(normal, normal, field) == null, "missing field identity at either end offers a copy without typing");
        var unknownField = new FocusedElementInfo { RuntimeId = [], IsEnabled = true };
        Expect(!field.DifferentElementFrom(unknownField) && !field.SameElementAs(unknownField) &&
            TargetGuard.CheckField(IntPtr.Zero, field, unknownField, normal, normal, normal) is { OfferCopy: true },
            "an incomplete focus event proves neither a switch nor permission to type");
        field.ValueReadOnly = true;
        var unlocked = new FocusedElementInfo { RuntimeId = field.RuntimeId, ControlTypeId = field.ControlTypeId, IsEnabled = true, ValueReadOnly = false };
        Expect(Check(normal, normal, field) is { OfferCopy: false, Reason: "選ばれている欄は読み取り専用です。" } &&
            TargetGuard.CheckField(IntPtr.Zero, field, unlocked, normal, normal, normal) is { OfferCopy: false },
            "a read-only field at either end prevents insertion without a permission prompt");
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
        await AutomaticSpellingTests.CheckWordsAsync(controller, Expect, cold: false);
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
                g.Readings is ["しんど"] && g.Forms is ["震度", "深度"]),
            "confirmed typing changes reach a running dictation session");
        foreach (var (input, expectedText) in new[] {
            ("青い花。", "青い花。"),
            ("震度モデルと地震の震度", "深度モデルと地震の震度"),
            ("学習の深度を確認する。", "学習の進度を確認する。"),
            ("橋を渡り、橋でご飯を食べる。", "橋を渡り、箸でご飯を食べる。"),
            ("地震の震度は五です。", "地震の震度は五です。")
        })
        {
            var watch = Stopwatch.StartNew();
            string result = await Decide(input);
            Expect(result == expectedText, $"after learning: {input} → {result} ({watch.ElapsedMilliseconds} ms)");
        }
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
        // Load the optional audio model before the test editor starts its focus and lifetime checks.
        string? pcm = Environment.GetEnvironmentVariable("KOETYPE_DEPTH_PCM");
        string? numeric = Environment.GetEnvironmentVariable("KOETYPE_PARENTHESES_PCM");
        string? digit = Environment.GetEnvironmentVariable("KOETYPE_DIGIT_PCM");
        using var recognizer = pcm == null && numeric == null && digit == null ? null : new MultilingualRecognizer(
            Path.GetFullPath(Path.Combine(models, "..", "native")), Path.GetFullPath(models));
        if (!Available(Keys.Escape) || !Available(Keys.Space))
            throw new Exception("Another recording or shortcut is active; the test cannot own the review keys");
        await WithTarget(output, async start =>
        {
            Task<FocusedElementInfo?> startFocus = FocusedElementInfo.QueryAsync(TimeSpan.FromMilliseconds(800));
            var original = new FocusedElementInfo { RuntimeId = new[] { 3, 1 }, IsEnabled = true };
            var other = new FocusedElementInfo { RuntimeId = new[] { 3, 2 }, IsEnabled = true };
            Expect(TargetGuard.Check(start, original, start, other) is { Status: ResultStatus.NotInserted, OfferCopy: true },
                "a different field at the final guard blocks insertion and offers the result for copying");
            original.IsPassword = true;
            Expect(TargetGuard.Check(start, original, start, other) is { OfferCopy: false }, "a password field at recording start is refused");
            original.IsPassword = false;
            other.IsPassword = true;
            Expect(TargetGuard.Check(start, original, start, other) is { OfferCopy: false }, "a password field at insertion time is refused");
            Expect(await Decide(raw) == expected, "initial rankings for all four spellings");
            const string text = "既存の文章：";
            int count = 0;
            InsertOutcome outcome = await TextInsertion.RunAsync(text, start, startFocus, 0, CancellationToken.None, () => count++);
            for (int i = 0; i < 40 && Read(output) != text; i++) await Task.Delay(50);
            Expect(outcome.Status == ResultStatus.Inserted && count == 1, "single dispatch: " + outcome.Status + " " + outcome.Reason);
            Expect(Read(output) == text, "the test field holds exactly the chosen text");
            // Retain a prefix throughout dictation and every replacement.
            AccessRecovery(start, text);
            Expect(Read(output) == text, "offering a copy does not paste or retry");
            dictionary.Replace([]);
            // Exercise the real global shortcut without taking over the resident app's Copilot key.
            if (!keys.TrySetDictationHotkey(new(HotkeyModifiers.None, Keys.F24)))
                throw new Exception("Could not register the test recording key");
            await ReconvertAsync(controller, service, settings, history, start, output, text, models, folder, recognizer, pcm, numeric, digit);
        });
    }

    private static async Task WithTarget(string output, Func<TargetSnapshot, Task> test)
    {
        using Process child = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, $"--target \"{output}\"") { UseShellExecute = false })!;
        NativeMethods.AllowSetForegroundWindow(child.Id);
        try
        {
            for (int i = 0; i < 100; i++)
            {
                await Task.Delay(100);
                TargetSnapshot now = TargetSnapshot.Capture();
                // During startup the form can have focus before Shown selects
                // the actual editor. Bind the test to that specific field.
                if (now.ProcessId == (uint)child.Id && long.TryParse(Read(output + ".ready"), out var field) &&
                    now.FocusWindow == (IntPtr)field && EditControlInsertion.IsStandardEdit(now.FocusWindow))
                {
                    await test(now);
                    return;
                }
                if (i % 10 == 5)
                {
                    child.Refresh();
                    Release(0xFF);
                    NativeMethods.SetForegroundWindow(child.MainWindowHandle);
                }
            }
            throw new Exception("Test window did not come to the foreground");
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

    private static async Task Until(Func<bool> condition, string description, int timeoutMs = 3000)
    {
        var watch = Stopwatch.StartNew();
        while (watch.ElapsedMilliseconds < timeoutMs)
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

    private static async Task ReconvertAsync(DictationController controller, Recording service, DesktopSettings settings,
        ResultHistory history, TargetSnapshot start, string output, string committed, string models, string folder,
        MultilingualRecognizer? recognizer, string? pcm, string? numeric, string? digit)
    {
        SpellingStrip? VisibleStrip() => Application.OpenForms.OfType<SpellingStrip>().SingleOrDefault(s => s.Visible);
        string initial = "", current = "", passedKeys = "";
        string Field() => committed + current;
        bool KeysMatch() => Read(output + ".keys") == passedKeys;
        int Changes() => Read(output + ".changes").Length;
        async Task Ordinary(Keys key, string value)
        {
            int before = Changes();
            Key(start, key);
            passedKeys += key.ToString();
            committed += current + value;
            initial = current = "";
            try
            {
                await Until(() => KeysMatch() && Read(output) == committed && !controller.CanReconvert &&
                    VisibleStrip() == null, $"ordinary {key} passes through once and ends reconversion");
            }
            catch
            {
                Console.WriteLine($"Ordinary {key}: text matches={Read(output) == committed}, keys match={KeysMatch()}, " +
                    $"length={Read(output).Length}/{committed.Length}, caret={SendMessage(start.FocusWindow, 0x00B0, 0, 0).ToInt64() & 65535}, " +
                    $"key count difference={Read(output + ".keys").Length - passedKeys.Length}, available={Available(key)}, " +
                    $"changes={Changes() - before}, active={controller.CanReconvert}, pid={TargetSnapshot.Capture().ProcessId}/{start.ProcessId}");
                throw;
            }
            Expect(Changes() == before + 1, $"only the ordinary {key} changes the field");
        }
        async Task ClearLastCharacter()
        {
            Select(start, committed.Length - 1, committed.Length);
            SendMessage(start.FocusWindow, 0x0303, 0, 0); // WM_CLEAR
            committed = committed[..^1];
            await Until(() => Read(output) == committed, "remove the final character in the test editor");
        }
        async Task Record(string? transcript, string expected, bool editable = true, bool hold = false)
        {
            if (transcript != null) service.Decode = (_, _) => transcript;
            var previousResult = history.Latest;
            committed += current;
            initial = current = "";
            Key(start, Keys.F24, hold: hold);
            try
            {
                await Until(() => controller.Phase == DictationPhase.Recording, "first recording key starts recording");
                if (hold) await Task.Delay(650);
            }
            finally { if (hold) Release((int)Keys.F24); }
            Expect(!controller.CanReconvert && VisibleStrip() == null && Read(output) == committed && KeysMatch(),
                "one press starts the next recording with all preceding text intact");
            if (hold)
            {
                await Task.Delay(150);
                Expect(controller.Phase == DictationPhase.Recording && VisibleStrip() == null,
                    "releasing a long press keeps recording");
                await Ordinary(Keys.Space, " ");
                Expect(controller.Phase == DictationPhase.Recording && VisibleStrip() == null,
                    "Space does not stop recording");
                await ClearLastCharacter(); // Restore the starting text before checking insertion.
            }
            int before = Changes();
            Key(start, Keys.F24);
            initial = current = expected;
            await Until(() => controller.Phase == DictationPhase.Idle, "second press inserts " + expected, 10000);
            try { await Until(() => Read(output) == Field(), "exactly one initial insertion: " + expected); }
            catch
            {
                var last = history.Latest;
                Console.WriteLine($"Insertion: new result={!ReferenceEquals(last, previousResult)}, status={last?.Status}, " +
                    $"ranked as expected={last?.Text == expected}, field unchanged={Read(output) == committed}, " +
                    $"changes={Changes() - before}, keys match={KeysMatch()}, focus retained={TargetSnapshot.Capture().FocusWindow == start.FocusWindow}");
                throw;
            }
            Expect(Changes() == before + 1 && !ReferenceEquals(history.Latest, previousResult) &&
                history.Latest is { Status: ResultStatus.Inserted } latest &&
                latest.Text == expected && controller.CanReconvert == editable && VisibleStrip() == null && KeysMatch() &&
                TargetSnapshot.Capture().FocusWindow == start.FocusWindow,
                "idle after insertion with no candidate window or Enter: " + expected);
        }
        async Task<SpellingStrip> Press(Keys key, string selected, string? changed = null)
        {
            Key(start, key);
            current = changed ?? current;
            try
            {
                await Until(() => !controller.CanReconvert || VisibleStrip()?.AccessibleDescription == selected && Read(output) == Field(),
                    $"{key} → {selected} in the actual field: {current}");
                if (!controller.CanReconvert)
                {
                    var now = TargetSnapshot.Capture();
                    throw new Exception($"Review ended during {key}: editor={now.ProcessId == start.ProcessId}, " +
                        $"popup process={now.IsOwnProcess}, foreground class={now.ClassName}");
                }
            }
            catch
            {
                Console.WriteLine($"Review: selected={VisibleStrip()?.AccessibleDescription ?? "(closed)"}, " +
                    $"active={controller.CanReconvert}, field matches={Read(output) == Field()}, keys match={KeysMatch()}, " +
                    $"focus retained={TargetSnapshot.Capture().FocusWindow == start.FocusWindow}, status={history.Latest?.Status}");
                throw;
            }
            var strip = VisibleStrip()!;
            Expect(controller.CanReconvert && !strip.ContainsFocus && KeysMatch() &&
                TargetSnapshot.Capture().FocusWindow == start.FocusWindow &&
                Screen.FromHandle(start.Foreground).WorkingArea.Contains(strip.Bounds),
                $"{key} changes selection or spelling without leaking keys or taking focus");
            return strip;
        }
        async Task Choose(string word, string expected)
        {
            var seen = new HashSet<string?>();
            int offset = expected.IndexOf(word, StringComparison.Ordinal);
            string prefix = committed + expected[..offset], suffix = expected[(offset + word.Length)..];
            while (VisibleStrip()?.AccessibleDescription is { } selected && selected != word)
            {
                if (!seen.Add(selected)) throw new Exception("Missing candidate: " + word + " in " + string.Join(", ", seen));
                Key(start, Keys.Space);
                await Until(() => VisibleStrip()?.AccessibleDescription is { } next && next != selected &&
                    Read(output) == prefix + next + suffix, "next candidate in the real field from " + selected);
            }
            current = expected;
            Expect(VisibleStrip()?.AccessibleDescription == word && Read(output) == Field() && KeysMatch(),
                "only the selected occurrence changed to " + word);
        }
        async Task Finish(Keys key)
        {
            int before = Changes();
            Key(start, key);
            if (key == Keys.Escape) current = initial;
            await Until(() => !controller.CanReconvert && VisibleStrip() == null && Read(output) == Field(),
                $"{key} ends reconversion with {current}");
            await Task.Delay(80);
            Expect(KeysMatch() && Read(output) == Field() && controller.Phase == DictationPhase.Idle &&
                (key != Keys.Enter || Changes() == before),
                key == Keys.Escape ? "Esc restores the initial insertion" : "Enter confirms without sending or duplicating text");
        }

        if (pcm != null)
        {
            service.Samples = File.ReadAllBytes(pcm);
            service.Decode = (samples, token) => recognizer!.Transcribe(samples, new RecordingLanguage(), token);
        }
        await Record(null, "深度モデルと地震の震度です。");
        await Task.Delay(500);
        Expect(VisibleStrip() == null && Read(output) == Field() && controller.CanReconvert,
            "the inserted result stays in place without opening a candidate window");
        const string clear = "日本の実質賃金について教えてください。";
        if (numeric != null)
        {
            service.Samples = File.ReadAllBytes(numeric);
            service.Decode = (samples, token) => recognizer!.Transcribe(samples, new RecordingLanguage(), token);
            await Record(null, "（4.5）");
        }
        else await Record("（4.5）", "（4.5）");
        await Press(Keys.Space, "「4.5」", "「4.5」");
        await Press(Keys.Space, "『4.5』", "『4.5』");
        await Press(Keys.Down, "【4.5】", "【4.5】");
        await Finish(Keys.Escape);
        await Record("4.5。", "4.5。");
        await Press(Keys.Space, "（4.5）", "（4.5）");
        await Finish(Keys.Enter);
        await Record("1234", "1234");
        await Press(Keys.Space, "1,234", "1,234");
        await Finish(Keys.Enter);
        await Record("2026年12月27日。", "2026年12月27日。");
        await Press(Keys.Space, "2026/12/27", "2026/12/27");
        await Finish(Keys.Enter);
        Expect(history.Latest?.Text == "2026/12/27" && controller.Dictionary.Entries.Count == 0,
            "number choices update history without teaching a word");
        if (digit != null)
        {
            service.Samples = File.ReadAllBytes(digit);
            service.Decode = (samples, token) => recognizer!.Transcribe(samples, new RecordingLanguage(), token);
            await Record(null, "3っていうものから始まる。");
            await Press(Keys.Right, "3");
            await Press(Keys.Space, "さん", "さんっていうものから始まる。");
            await Finish(Keys.Enter);
        }
        foreach (var (_, text, reading) in DigitCases.Sentences)
        {
            await Record(text, text);
            await Press(Keys.Right, text[..1]);
            await Press(Keys.Space, reading, reading + text[1..]);
            await Finish(Keys.Enter);
        }
        await Record("３から始まる。", "３から始まる。");
        await Press(Keys.Right, "３");
        await Press(Keys.Up, "サン", "サンから始まる。");
        await Press(Keys.Up, "さん", "さんから始まる。");
        await Press(Keys.Right, "から");
        await Press(Keys.Left, "さん");
        await Finish(Keys.Escape);
        await Record("第3回。", "第3回。");
        await Press(Keys.Right, "第");
        await Press(Keys.Right, "3");
        await Press(Keys.Space, "さん", "第さん回。");
        await Press(Keys.Space, "サン", "第サン回。");
        await Press(Keys.Space, "3", "第3回。");
        await Finish(Keys.Enter);
        await Record("3。", "3。");
        await Press(Keys.Space, "さん。", "さん。");
        await Press(Keys.Space, "サン。", "サン。");
        await Press(Keys.Space, "（3）", "（3）");
        await Finish(Keys.Escape);
        await Record("3、3月3日。", "3、3月3日。");
        await Press(Keys.Right, "3");
        await Press(Keys.Space, "さん", "さん、3月3日。");
        await Finish(Keys.Enter);
        await Record("3と5。", "3と5。");
        await Press(Keys.Right, "3");
        await Press(Keys.Space, "さん", "さんと5。");
        await Press(Keys.Right, "5");
        await Press(Keys.Space, "ご", "さんとご。");
        await Finish(Keys.Enter);
        Expect(controller.Dictionary.Entries.Count == 0, "choosing a digit reading never teaches a replacement");
        foreach (string heard in new[] { "角2", "角に", "核に", "角２" })
        {
            await Record(heard + "。", heard + "。");
            await Press(Keys.Right, heard[..1]);
            int unchanged = Changes();
            await Press(Keys.Shift | Keys.Right, heard);
            await Press(Keys.Shift | Keys.Left, heard[..1]);
            await Press(Keys.Shift | Keys.Right, heard);
            Expect(Changes() == unchanged, "resizing does not rewrite the editor");
            await Press(Keys.Space, "角煮", "角煮。");
            await Press(Keys.Shift | Keys.Left, heard[..1], heard + "。");
            await Press(Keys.Shift | Keys.Right, heard);
            await Press(Keys.Space, "角煮", "角煮。");
            await Finish(heard == "角2" ? Keys.Enter : Keys.Escape);
        }
        await Record("核に。", "核に。");
        await Press(Keys.Shift | Keys.Left, "核に");
        await Press(Keys.Shift | Keys.Right, "核");
        await Finish(Keys.Escape);
        await Record("紙と雨。", "紙と雨。");
        await Press(Keys.Shift | Keys.Left, "と雨");
        await Press(Keys.Shift | Keys.Left, "紙と雨");
        await Press(Keys.Shift | Keys.Right, "と雨");
        await Press(Keys.Shift | Keys.Right, "雨");
        await Press(Keys.Left, "紙");
        await Press(Keys.Shift | Keys.Right, "紙と");
        await Press(Keys.Shift | Keys.Right, "紙と雨");
        await Press(Keys.Up, "カミトアメ", "カミトアメ。");
        await Finish(Keys.Escape);
        await Record("角2を食べる。", "角2を食べる。");
        await Press(Keys.Shift | Keys.Right, "角2");
        await Press(Keys.Space, "角煮", "角煮を食べる。");
        await Press(Keys.Right, "食べる");
        await Press(Keys.Left, "角煮");
        await Finish(Keys.Enter);
        Expect(controller.Dictionary.Entries.Count == 0, "combined corrections never teach individual words");
        await Record("確認。", "確認。");
        await Press(Keys.Space, "角煮", "角煮。");
        await Finish(Keys.Enter);
        Expect(controller.Dictionary.Entries.Count == 0, "a misheard final ん does not teach a different reading");
        foreach (string fragment in new[] { "角20", "角2.5", "角2/3", "角2月3日", "角A2", "角、雨" })
        {
            await Record(fragment, fragment);
            await Press(Keys.Shift | Keys.Right, "角");
            await Finish(Keys.Escape);
        }
        await Record("紙、角2。", "紙、角2。");
        await Press(Keys.Right, "紙");
        await Press(Keys.Up, "カミ", "カミ、角2。");
        await Press(Keys.Right, "角");
        await Press(Keys.Shift | Keys.Right, "角2");
        await Press(Keys.Space, "角煮", "カミ、角煮。");
        await Finish(Keys.Enter);
        Expect(controller.Dictionary.Entries.Count == 1 && controller.Dictionary.Index.Candidates("かみ", "") is ["紙", "カミ"],
            "joining a range preserves a preceding correction of a different length");
        controller.Dictionary.Replace([]);
        await Record(clear, clear, hold: true);
        await Ordinary(Keys.D1, "1");
        await Record("紙と雨。", "紙と雨。");
        await Record("紙と雨。", "紙と雨。");
        await Press(Keys.Left, "雨");
        await Press(Keys.Up, "アメ", "紙とアメ。");
        await Finish(Keys.Escape);
        Expect(committed.EndsWith("紙と雨。", StringComparison.Ordinal) && Read(output).EndsWith("紙と雨。紙と雨。", StringComparison.Ordinal),
            "Esc restores just the latest of two identical utterances");
        const string mixed = "日本。新しい仕様についてお話しします。実質。";
        await Record(mixed, mixed);
        var strip = await Press(Keys.Right, "日本");
        await Press(Keys.Left, "実質");
        await Press(Keys.Right, "日本");
        await Navigate(start, strip, "仕様");
        await Press(Keys.Space, "使用", mixed.Replace("仕様", "使用"));
        var typed = new CorrectionDictionary(Path.Combine(folder, "dictionary.json"));
        Expect(typed.Entries.Count == 0, "live substitutions are not learned before confirmation");
        if (Environment.GetEnvironmentVariable("KOETYPE_STRIP_SHOT") is string file)
        {
            using var bitmap = new Bitmap(strip.Width, strip.Height);
            strip.DrawToBitmap(bitmap, strip.ClientRectangle);
            bitmap.Save(file, System.Drawing.Imaging.ImageFormat.Png);
        }
        await Ordinary(Keys.D2, "2");
        typed.Refresh();
        Expect(typed.Entries.Count == 1 && typed.Index.Candidates("しよう", "仕様") is ["仕様", "使用"],
            "only the confirmed correction is learned");
        typed.Replace([]);
        const string depth = "深度モデルと地震の震度です。";
        await Record("震度モデルと地震の震度です。", depth);
        await Press(Keys.Space, "深度");
        await Press(Keys.Up, "シンド", "シンドモデルと地震の震度です。");
        await Press(Keys.Up, "しんど", "しんどモデルと地震の震度です。");
        await Press(Keys.Down, "シンド", "シンドモデルと地震の震度です。");
        await Press(Keys.Down, "深度", depth);
        await Press(Keys.Right, "モデル");
        await Press(Keys.Up, "もでる", "深度もでると地震の震度です。");
        await Press(Keys.Down, "モデル", depth);
        await Press(Keys.Left, "深度");
        const string progress = "進度モデルと地震の震度です。";
        await Choose("進度", progress);
        await Press(Keys.Left, "震度");
        await Press(Keys.Up, "シンド", "進度モデルと地震のシンドです。");
        await Press(Keys.Down, "震度", progress);
        await Press(Keys.Right, "進度");
        Expect(Read(output) == Field() && controller.Dictionary.Entries.Count == 0,
            "same readings are independent; scrolling back retains the edit; no preview is learned");
        await Finish(Keys.Enter);
        typed.Refresh();
        Expect(typed.Index.Candidates("しんど", "震度") is ["深度", "進度"],
            "shared typing lookup gets the displayed AI choice and final spelling, not the raw recognition");

        settings.SpeechLanguage = "ja";
        await Record("橋と橋。", "橋と橋。");
        await Press(Keys.Down, "橋");
        await Press(Keys.Up, "ハシ", "ハシと橋。");
        await Press(Keys.Up, "はし", "はしと橋。");
        await Press(Keys.Right, "橋");
        await Choose("箸", "はしと箸。");
        await Press(Keys.Left, "はし");
        await Finish(Keys.Enter);
        typed.Refresh();
        Expect(typed.Index.Candidates("はし", "橋") is ["橋", "はし", "箸"], "both corrections saved together without an intermediate spelling");

        await Record("紙。", "紙。");
        strip = await Press(Keys.Up, "カミ", "カミ。");
        var list = strip.Controls.OfType<ListBox>().Single();
        Expect(list.SelectedIndex == 1 && list.GetItemRectangle(1).Top == list.GetItemRectangle(0).Bottom &&
            list.Items.Cast<string>().Take(3).SequenceEqual(["かみ", "カミ", "紙"]),
            "single-word Up opens a vertical list at katakana");
        int edits = Changes();
        Key(start, Keys.Right);
        await Press(Keys.Shift | Keys.Space, "かみ", "かみ。");
        Key(start, Keys.Left);
        await Press(Keys.Down, "カミ", "カミ。");
        Expect(Changes() == edits + 2, "neither horizontal arrow changes a single word");
        await Press(Keys.Up, "かみ", "かみ。");
        string lastWord = (string)list.Items[^1]!;
        await Press(Keys.Up, lastWord, lastWord + "。");
        Expect(list.TopIndex > 0 && list.ClientRectangle.Contains(list.GetItemRectangle(list.SelectedIndex)),
            "wrapping to the last candidate displays the final page");
        int row = list.TopIndex;
        var hit = list.GetItemRectangle(row);
        int point = ((hit.Top + hit.Height / 2) << 16) | (hit.Width / 2);
        SendMessage(list.Handle, 0x0201, 1, point);
        SendMessage(list.Handle, 0x0202, 0, point);
        current = list.Items[row] + "。";
        await Until(() => list.SelectedIndex == row && Read(output) == Field(), "absolute candidate click on the final page");
        Expect(!strip.ContainsFocus && TargetSnapshot.Capture().FocusWindow == start.FocusWindow && KeysMatch(),
            "click changes the spelling and leaves focus in the editor");
        await Finish(Keys.Escape);

        await Record("紙。", "紙。");
        Key(start, Keys.Space);
        await Until(() => VisibleStrip()?.AccessibleDescription is { Length: > 0 } next && next != "紙" &&
            Read(output) == committed + next + "。", "the first Space immediately changes a single word");
        await Choose("神", "神。");
        await Finish(Keys.Escape);
        typed.Refresh();
        Expect(typed.Entries.Count == 2 && KeysMatch(), "single-word cancellation never learns an intermediate spelling");

        const string scripts = "GitHub 123 😀 紙に文字を書く。";
        await Record(scripts, scripts);
        await Press(Keys.Left, "書く");
        await Choose("描く", "GitHub 123 😀 紙に文字を描く。");
        await Finish(Keys.Escape);

        var previous = typed.Entries;
        typed.Replace(AutomaticSpellingTests.Fragments);
        const string talent = "実際には天賦の才がある。";
        await Record(talent, talent);
        await Press(Keys.Right, "実際");
        await Press(Keys.Right, "天賦");
        await Press(Keys.Right, "才");
        await Press(Keys.Down, "際", "実際には天賦の際がある。");
        await Finish(Keys.Escape);
        typed.Refresh();
        Expect(typed.Index.Candidates("さい", "才") is ["際", "才"] && typed.Entries.Count == AutomaticSpellingTests.Fragments.Length,
            "changing a whole word and cancelling leaves the original groups intact");
        const string name = "天武の才を持っています。";
        await Record(name, name);
        await Press(Keys.Right, "天武");
        await Press(Keys.Down, "天賦", "天賦の才を持っています。");
        await Finish(Keys.Enter);
        typed.Refresh();
        Expect(typed.Entries.Count == AutomaticSpellingTests.Fragments.Length,
            "choosing the alternate reading leaves the proper name out of the homophone group");
        string longAlias = new('長', 40);
        typed.Replace([..previous, new(["画像用モデル", "VisionEngine", longAlias], "がぞうもでる"), new(["E-Sensor"], "じしん")]);
        const string compound = "画像モデルとE-Sensorの震度。";
        await Record("画像モデルと地震の震度。", compound);
        strip = await Press(Keys.Right, "画像モデル");
        list = strip.Controls.OfType<ListBox>().Single();
        Expect(strip.AccessibleDescription == "画像モデル" && strip.ClientRectangle.Contains(list.Bounds) &&
            list.ClientRectangle.Contains(list.GetItemRectangle(2)),
            "a long alias leaves room for both kana and the initial compound");
        await Press(Keys.Up, "ガゾウモデル", "ガゾウモデルとE-Sensorの震度。");
        await Press(Keys.Up, "がぞうもでる", "がぞうもでるとE-Sensorの震度。");
        await Press(Keys.Down, "ガゾウモデル", "ガゾウモデルとE-Sensorの震度。");
        await Press(Keys.Down, "画像モデル", compound);
        await Press(Keys.Down, "画像用モデル", "画像用モデルとE-Sensorの震度。");
        await Press(Keys.Right, "震度");
        await Press(Keys.Left, "画像用モデル");
        await Press(Keys.Up, "画像モデル", compound);
        await Finish(Keys.Enter);
        typed.Refresh();
        Expect(typed.Index.Candidates("じしん", "地震") is ["E-Sensor"] &&
            typed.Index.Candidates("がぞうもでる", "画像モデル") is ["画像用モデル", "VisionEngine", var last] && last == longAlias,
            "phonetic compound spans multiple nouns; fixed term skipped; reverted choice is not learned");
        typed.Replace(previous);

        await Record("紙と雨。", "紙と雨。");
        await Press(Keys.Right, "紙");
        await Press(Keys.Up, "カミ", "カミと雨。");
        await Record(clear, clear);
        typed.Refresh();
        Expect(typed.Entries.Count == 2 && committed.EndsWith("カミと雨。", StringComparison.Ordinal),
            "the next recording keeps the live edit without teaching it");
        await Finish(Keys.Enter);

        foreach (var (language, transcript) in new[] { ("en", "Tokyo 東京"), ("auto", "Please open the window."), ("auto", "中文输入，震度模型。") })
        {
            settings.SpeechLanguage = language;
            await Record(transcript, transcript, editable: false);
            await Ordinary(Keys.Space, " ");
        }
        settings.SpeechLanguage = "auto";

        using (var coldKeys = new HotkeyManager())
        using (var coldMark = new RecordingIndicator())
        using (var cold = new DictationController(service, null, coldKeys, coldMark, new ResultHistory(),
            () => settings, controller.Dictionary, Task.FromResult<SpellingModel?>(null)))
        {
            coldKeys.CancelPressed += (_, _) => cold.Cancel();
            await AutomaticSpellingTests.CheckWordsAsync(cold, Expect, cold: true);
            service.Decode = (_, _) => "紙と雨。";
            cold.HandleHotkey();
            cold.HandleHotkey();
            committed += "紙と雨。";
            await Until(() => cold.Phase == DictationPhase.Idle && cold.CanReconvert && Read(output) == committed,
                "initial insertion with no scoring model");
            Expect(VisibleStrip() == null, "the cold model does not force a candidate window");
            Key(start, Keys.Right);
            Key(start, Keys.Right);
            Key(start, Keys.Up);
            await Until(() => VisibleStrip()?.AccessibleDescription == "アメ" && Read(output) == committed[..^2] + "アメ。",
                "rapid navigation during a fresh lookup");
            Key(start, Keys.Escape);
            await Until(() => !cold.CanReconvert && Read(output) == committed, "cancel before model readiness");
            Expect(VisibleStrip() == null && KeysMatch(),
                "keyboard review works before model readiness; queued navigation stays ordered");
        }

        // A change of permissions during recognition must block the first write.
        using (var resume = new ManualResetEventSlim())
        {
            service.Decode = (_, token) => { resume.Wait(TimeSpan.FromSeconds(3), token); return "読み取り専用。"; };
            controller.HandleHotkey();
            controller.HandleHotkey();
            await Until(() => controller.Phase == DictationPhase.Transcribing, "read-only target test");
            if (SendMessage(start.FocusWindow, 0x00CF, 1, 0) == 0) throw new Exception("EM_SETREADONLY failed");
            try
            {
                int before = Changes();
                resume.Set();
                await Until(() => controller.Phase == DictationPhase.Idle, "read-only field refuses insertion");
                Expect(history.Latest is { Status: ResultStatus.NotInserted, Text: "読み取り専用。" } &&
                    Changes() == before && Read(output) == committed && !controller.CanReconvert && VisibleStrip() == null,
                    "no initial write or reconversion when the field becomes read-only");
            }
            finally { SendMessage(start.FocusWindow, 0x00CF, 0, 0); }
        }

        // The original caret no longer exists after deleting the last character.
        // Switching back during decoding must not authorize a new insertion point.
        using (var resume = new ManualResetEventSlim())
        {
            var offers = new List<DictationResult>();
            controller.InputBlocked += offers.Add;
            service.Decode = (_, token) => { resume.Wait(TimeSpan.FromSeconds(3), token); return "紙。"; };
            using (var process = Process.GetCurrentProcess())
            {
                process.PriorityClass = ProcessPriorityClass.BelowNormal;
                controller.HandleHotkey();
                process.Refresh();
                Expect(process.PriorityClass == ProcessPriorityClass.AboveNormal,
                    "recording restores recognition priority after an idle demotion");
            }
            controller.HandleHotkey();
            await Until(() => controller.Phase == DictationPhase.Transcribing, "start recognition");
            Key(start, Keys.Enter);
            await Task.Delay(100);
            Expect(KeysMatch() && Read(output) == committed, "early Enter does not reach the target during decoding");
            File.WriteAllText(output + ".switch", "");
            await Until(() => TargetSnapshot.Capture() is { } now && now.ProcessId == start.ProcessId &&
                now.Foreground == start.Foreground && now.FocusWindow != start.FocusWindow &&
                EditControlInsertion.IsStandardEdit(now.FocusWindow), "move during recognition");
            await Task.Delay(150);
            File.Delete(output + ".switch");
            File.WriteAllText(output + ".return", "");
            await Until(() => TargetSnapshot.Capture().FocusWindow == start.FocusWindow, "return to original field");
            await ClearLastCharacter();
            int before = Changes();
            resume.Set();
            await Until(() => controller.Phase == DictationPhase.Idle, "discard late insertion");
            Expect(history.Latest is { Status: ResultStatus.NotInserted, Text: "紙。" } &&
                Changes() == before && Read(output) == committed && Read(output + ".other") == "" && KeysMatch() && !controller.CanReconvert,
                "a lost insertion point prevents insertion even after returning to the original field");
            controller.InputBlocked -= offers.Add;
            Expect(offers.Count == 1 && offers[0] == history.Latest,
                "a delayed result blocked by a lost insertion point is offered for copying exactly once");
        }

        using var release = new ManualResetEventSlim();
        service.Decode = (_, token) => { release.Wait(TimeSpan.FromSeconds(3), token); return "青井さんと連絡する。"; };
        controller.HandleHotkey();
        controller.HandleHotkey();
        await Until(() => controller.Phase == DictationPhase.Transcribing, "delayed recognition");
        Key(start, Keys.Enter);
        await Task.Delay(100);
        release.Set();
        initial = current = "青井さんと連絡する。";
        await Until(() => controller.Phase == DictationPhase.Idle && controller.CanReconvert && Read(output) == Field(),
            "early Enter leaves the inserted text editable");
        Expect(VisibleStrip() == null && KeysMatch(), "early Enter cannot send a chat message or open candidates");
        await Press(Keys.Right, "青井");
        await Choose("葵", "葵さんと連絡する。");
        File.WriteAllText(output + ".switch", "");
        await Until(() => !controller.CanReconvert && VisibleStrip() == null, "target switch releases the keys");
        var second = TargetSnapshot.Capture();
        if (second.ProcessId != start.ProcessId || second.Foreground != start.Foreground ||
            second.FocusWindow == start.FocusWindow || !EditControlInsertion.IsStandardEdit(second.FocusWindow))
            throw new Exception("Second test field is not focused");
        Key(second, Keys.Space);
        await Until(() => Read(output + ".other") == " ", "Space passes through in the other field");
        typed.Refresh();
        Expect(Read(output) == Field() && KeysMatch() && !controller.CanReconvert && VisibleStrip() == null &&
            typed.Entries.Count == 2 && Read(output + ".other") == " ",
            "focus change leaves both fields intact and never teaches an unconfirmed edit");
    }

    private static void Select(TargetSnapshot target, int from, int to)
    {
        RequireFocus(target);
        SendMessage(target.FocusWindow, 0x00B1, from, to); // EM_SETSEL
        var actual = SendMessage(target.FocusWindow, 0x00B0, 0, 0).ToInt64(); // EM_GETSEL
        if (actual != (from | (to << 16)))
            throw new Exception($"Expected selection {from}..{to}, got {actual & 65535}..{actual >> 16}");
    }

    private static async Task RecordingPositionAsync(string folder, TargetSnapshot first)
    {
        string output = Path.Combine(folder, "position.txt");
        using var keys = new HotkeyManager();
        using var indicator = new RecordingIndicator();
        var history = new ResultHistory();
        var service = new Recording();
        using var controller = new DictationController(service, null, keys, indicator, history,
            () => new DesktopSettings { MuteWhileRecording = false }, new CorrectionDictionary(Path.Combine(folder, "position.json")),
            Task.FromResult<SpellingModel?>(null));
        keys.DictationPressed += (_, _) => controller.HandleHotkey();
        keys.CancelPressed += (_, _) => controller.Cancel();
        if (!keys.TrySetDictationHotkey(new(HotkeyModifiers.None, Keys.F24))) throw new Exception("F24 is unavailable");
        const string spoken = "紙。";
        service.Decode = (_, _) => spoken;
        var offers = new List<DictationResult>();
        controller.InputBlocked += offers.Add;

        async Task Begin(int from, int to)
        {
            Select(first, from, to);
            Key(first, Keys.F24);
            await Until(() => controller.Phase == DictationPhase.Recording, "start dictation on the original range");
            await Task.Delay(250);
        }
        async Task Stop(TargetSnapshot active, ResultStatus status)
        {
            var previous = history.Latest;
            Key(active, Keys.F24);
            await Until(() => controller.Phase == DictationPhase.Idle, "finish dictation after the move", 10000);
            Expect(history.Latest is { Text: spoken } result && result != previous && result.Status == status &&
                !Application.OpenForms.OfType<SpellingStrip>().Any(s => s.Visible),
                $"new result after the move: expected {status}, got {history.Latest?.Status} {history.Latest?.Note}");
        }
        async Task ReturnToFirst()
        {
            File.WriteAllText(output + ".return", "");
            await Until(() => !File.Exists(output + ".return") && TargetSnapshot.Capture().FocusWindow == first.FocusWindow,
                "focus the original test editor");
        }

        Key(first, Keys.D1);
        Key(first, Keys.D2);
        Key(first, Keys.D3);
        await Until(() => Read(output) == "123", "prepare the original text");
        File.WriteAllText(output + ".switch", "");
        await Until(() => TargetSnapshot.Capture() is { } now && now.Foreground == first.Foreground &&
            now.FocusWindow != first.FocusWindow && EditControlInsertion.IsStandardEdit(now.FocusWindow), "prepare a second editor");
        File.Delete(output + ".switch");
        var second = TargetSnapshot.Capture();
        Key(second, Keys.Space);
        await Until(() => Read(output + ".other") == " ", "prepare the second field");
        await ReturnToFirst();
        Select(first, 0, 1);
        controller.HandleHotkey();
        Key(first, Keys.D4);
        await Until(() => Read(output) == "423", "edit the original text immediately after starting");
        await Stop(first, ResultStatus.NotInserted);
        Expect(Read(output) == "423" && offers.Count == 1 && offers[0] == history.Latest,
            "an immediate same-length edit invalidates the opening offsets");
        offers.Clear();

        string value = Read(output);
        int changes = Read(output + ".changes").Length;
        Select(first, 1, 1);
        controller.HandleHotkey();
        Select(first, value.Length, value.Length);
        await Stop(first, ResultStatus.Inserted);
        value = value.Insert(1, spoken);
        Expect(Read(output) == value && Read(output + ".changes").Length == changes + 1 && Read(output + ".other") == " ",
            "moving the caret immediately inserts once at the recording-start position");

        await Begin(3, 4);
        Select(first, 0, 0);
        File.WriteAllText(output + ".switch", "");
        await Until(() => TargetSnapshot.Capture().FocusWindow == second.FocusWindow, "change fields while recording");
        File.Delete(output + ".switch");
        Select(second, 1, 1);
        Key(second, Keys.Space);
        await Until(() => Read(output + ".other") == "  ", "Space passes through once in the other field");
        Expect(controller.Phase == DictationPhase.Recording, "Space does not stop recording");
        await Stop(second, ResultStatus.Inserted);
        value = value.Remove(3, 1).Insert(3, spoken);
        Expect(Read(output) == value && Read(output + ".changes").Length == changes + 2 && Read(output + ".other") == "  " &&
            (!controller.CanReconvert || TargetSnapshot.Capture().FocusWindow == first.FocusWindow),
            "only the recording-start selection is replaced; the other field keeps its typing and keys");

        await ReturnToFirst();
        string app = output + ".app";
        using var decoded = new ManualResetEventSlim();
        service.Decode = (_, token) => { decoded.Wait(TimeSpan.FromSeconds(3), token); return spoken; };
        await Begin(2, 2);
        await WithTarget(app, async other =>
        {
            Key(other, Keys.D3);
            await Until(() => Read(app) == "3", "type in the other process while recording");
            var stopped = Stop(other, ResultStatus.Inserted);
            await Until(() => controller.Phase == DictationPhase.Transcribing, "recognize with another process active");
            Key(other, Keys.Space);
            await Until(() => Read(app) == "3 ", "Space works in the other process during recognition");
            decoded.Set();
            await stopped;
            value = value.Insert(2, spoken);
            Expect(Read(output) == value && Read(output + ".changes").Length == changes + 3 && Read(output + ".other") == "  " &&
                Read(app) == "3 " && Read(app + ".changes") == ".." && Read(app + ".other") == "" && offers.Count == 0 &&
                (!controller.CanReconvert || TargetSnapshot.Capture().FocusWindow == first.FocusWindow),
                "switching processes inserts once into the starting editor and leaves the other process untouched");
        });

        await ReturnToFirst();
        await Begin(1, 1);
        File.WriteAllText(output + ".switch", "");
        await Until(() => TargetSnapshot.Capture().FocusWindow == second.FocusWindow, "leave the target before cancelling");
        File.Delete(output + ".switch");
        var previous = history.Latest;
        Key(second, Keys.Escape);
        await Until(() => controller.Phase == DictationPhase.Idle, "cancel from the other field");
        Expect(history.Latest == previous && offers.Count == 0 && TargetSnapshot.Capture().FocusWindow == second.FocusWindow &&
            Read(output) == value && Read(output + ".other") == "  ", "cancel does not restore focus or insert text");

        await ReturnToFirst();
        await Begin(1, 1);
        File.WriteAllText(output + ".remove", "");
        await Until(() => !NativeMethods.IsWindow(first.FocusWindow) && TargetSnapshot.Capture().FocusWindow == second.FocusWindow,
            "destroy the recording-start control while leaving its window open");
        await Stop(second, ResultStatus.NotInserted);
        Expect(Read(output) == value && Read(output + ".changes").Length == changes + 3 && Read(output + ".other") == "  " &&
            !controller.CanReconvert && offers.Count == 1 && offers[0] == history.Latest,
            "a destroyed editor offers the result once without falling back to the surviving control");
        controller.InputBlocked -= offers.Add;
    }

    private static bool Available(Keys key)
    {
        const int probe = 0x4720;
        if (!NativeMethods.RegisterHotKey(IntPtr.Zero, probe, NativeMethods.MOD_NOREPEAT, (uint)key)) return false;
        return NativeMethods.UnregisterHotKey(IntPtr.Zero, probe);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

    private static void RequireFocus(TargetSnapshot target)
    {
        var now = TargetSnapshot.Capture();
        if (now.ProcessId != target.ProcessId || now.FocusWindow != target.FocusWindow ||
            now.Foreground != target.Foreground || now.InMenu || Control.ModifierKeys != Keys.None)
            throw new Exception($"Test field not ready: pid={now.ProcessId}/{target.ProcessId}, " +
                $"same field={now.FocusWindow == target.FocusWindow}, foreground={now.Foreground == target.Foreground}, " +
                $"menu={now.InMenu}, modifiers={Control.ModifierKeys}");
    }

    private static void Key(TargetSnapshot target, Keys key, bool hold = false)
    {
        RequireFocus(target);
        var down = new NativeMethods.INPUT { type = NativeMethods.INPUT_KEYBOARD };
        down.U.ki.wVk = (ushort)(key & Keys.KeyCode);
        // Numpad arrows can synthesize a Shift release when Num Lock is on.
        if ((key & Keys.KeyCode) is Keys.Left or Keys.Right) down.U.ki.dwFlags = 1; // KEYEVENTF_EXTENDEDKEY
        var up = down;
        up.U.ki.dwFlags |= NativeMethods.KEYEVENTF_KEYUP;
        var shift = new NativeMethods.INPUT { type = NativeMethods.INPUT_KEYBOARD };
        shift.U.ki.wVk = (ushort)Keys.ShiftKey;
        var release = shift;
        release.U.ki.dwFlags = NativeMethods.KEYEVENTF_KEYUP;
        NativeMethods.INPUT[] inputs = hold ? [down] : key.HasFlag(Keys.Shift) ? [shift, down, up, release] : [down, up];
        if (NativeMethods.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<NativeMethods.INPUT>()) != inputs.Length)
            throw new Exception("Test key not sent");
    }

    private static string Read(string file)
    {
        // The child writes its edit events while the parent observes them.
        try
        {
            if (!File.Exists(file)) return string.Empty;
            using var stream = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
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
            var box = new TextBox { Dock = DockStyle.Top, Multiline = false, ImeMode = ImeMode.Disable };
            form.Controls.Add(box);
            var other = new TextBox { Dock = DockStyle.Bottom, ImeMode = ImeMode.Disable };
            form.Controls.Add(other);
            other.TextChanged += (_, _) => File.WriteAllText(output + ".other", other.Text);
            // A periodic rewrite can truncate an unchanged result just as the parent reads it.
            box.TextChanged += (_, _) =>
            {
                File.AppendAllText(output + ".changes", ".");
                File.WriteAllText(output, box.Text);
            };
            // Include Enter and Esc even if the form handles them as dialog keys.
            box.PreviewKeyDown += (_, e) =>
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
                    box.Select(box.TextLength, 0);
                }
                if (File.Exists(output + ".remove"))
                {
                    File.Delete(output + ".remove");
                    other.Focus();
                    box.Dispose();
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
