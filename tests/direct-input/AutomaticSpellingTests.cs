using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Hamster.Spelling;
using KoeType.Desktop;

internal static class AutomaticSpellingTests
{
    internal static WordGroup[] Fragments =>
    [
        new(["転", "天", "点", "てん"], "てん"), new(["部", "ぶ"], "ぶ"), new(["際", "才"], "さい"),
        new(["っ", "ッ"], "っ"), new(["橋", "箸"], "はし")
    ];

    internal static async Task CheckWordsAsync(DictationController controller, Action<bool, string> expect, bool cold)
    {
        var dictionary = controller.Dictionary;
        var original = dictionary.Entries;
        dictionary.Replace(Fragments);
        try
        {
            using var windows = new WindowsCandidates();
            var digits = new SpellingIndex([["3", "さん"], ["３", "サン"]]);
            expect(digits.FindMatches("3.14").Count == 0 && digits.FindMatches("さん").Count == 1,
                "registered kana remain available without splitting numbers in auto-detect mode");
            foreach (string literal in new[] { "33", "３３", "3.14", "3点5", "3月3日", "３月３日", "3時5分",
                "3じ5ふん", "3/4", "3Ｄ", "A3", "https://example.org/3", "https://example.org/?id=3" })
            {
                var plan = await windows.TranscriptionAsync(literal, digits, null, default);
                var words = await windows.ReviewAsync(plan, digits, true, default);
                expect(!words.Any(w => w.Source.Any(char.IsDigit)), $"no editable digit in {literal}");
            }
            expect(WindowsJapanese.IsolatedDigit("3、12月3日", 0) && !WindowsJapanese.IsolatedDigit("3、4、5", 0),
                "a pause before a date is distinct from a number list");
            var sentence = await windows.TranscriptionAsync("3から始まる", digits, null, default);
            var first = (await windows.ReviewAsync(sentence, digits, true, default)).First(w => w.Selectable);
            expect(first is { Source: "3", Reading: "さん", Before: null, Candidates: ["3"] } &&
                await windows.ManualAsync(first.Reading, first.Source, first.Candidates) is ["さん", "サン", "3"],
                "a registered digit stays literal until explicitly changed, without learning");
            foreach (string raw in new[] { "実際", "実際には", "実際に試してみましょう。", "その際には、実際の例を見せてください。",
                "国際交流", "才能", "天才です。", "天武天皇", "才", "際", "天賦の才です。", "天賦の才を持っている。",
                "添付の際にはご注意ください。", "橋本さんが来た。", "学ぶ。", "実才には", "編集部", "社会人" })
            {
                var time = Stopwatch.StartNew();
                var plan = await controller.AutomaticAsync(raw, dictionary.Index, true, default);
                if (plan == null) throw new Exception("Missing word analysis: " + raw);
                var words = await windows.ReviewAsync(plan, dictionary.Index, true, default);
                string result = CorrectionDictionary.Compose(plan.Text, words, new int[words.Length]);
                expect(result == raw && !words.Any(w => w.Source is "っ" or "ぶ" or "天" or "橋") &&
                    (!raw.Contains("実際") || words.Any(w => w is { Source: "実際", Reading: "じっさい" })) &&
                    (!raw.Contains("実才") || words.Where(w => w.Selectable).ToArray() is [{ Source: "実才" }]) &&
                    (raw is not ("際" or "才") || words is [{ Reading: "さい", Candidates.Count: 2 }]),
                    $"whole words (cold: {cold}): {raw} → {result} ({time.ElapsedMilliseconds} ms, " +
                    $"{string.Join(", ", words.Select(w => $"{w.Source}/{w.Reading}"))})");
            }
            foreach (var (raw, expected) in new[] {
                ("てんぶのさい", "天賦の才"), ("てんぷのさい。", "天賦の才。"),
                ("てんぶのさいです。", "天賦の才です。"), ("てんぷのさいがある。", "天賦の才がある。"),
                ("てんぶのさいをもっています。", "天賦の才を持っています。"),
                ("かれにはてんぶのさいがある。", "彼には天賦の才がある。"),
                ("かいてんぶのさいずをみます。", "回転部のサイズを見ます。"),
                ("ふぁいるてんぷのさいには", "ファイル添付の際には") })
                expect(await RankAsync(controller, raw) == expected, $"phonetic expression: {raw} → {expected}");
            if (!cold)
            {
                expect(await RankAsync(controller, "わたしはじっさいにはたらいている。") == "私は実際に働いている。",
                    "kana restoration respects the same compound boundaries");
                foreach (var (raw, word) in new[] {
                    ("てんぶのさいのうをみます。", "才能"), ("てんぶのさいころをかいます。", "サイコロ"),
                    ("てんぶのさいとをひらきます。", "サイト") })
                {
                    string restored = await RankAsync(controller, raw);
                    expect(restored.Contains(word) && !restored.Contains("天賦"), $"keep adjacent words: {raw} → {restored}");
                }
            }
            dictionary.Replace([..Fragments, new(["天部の祭"], "てんぶのさい")]);
            expect(await RankAsync(controller, "てんぶのさいをもつ") == "天部の祭を持つ",
                "a fixed reading outranks the entire alternate reading");
            dictionary.Replace([..Fragments, new(["天武", "天夢"], "てんむ")]);
            var name = await controller.AutomaticAsync("天武の才", dictionary.Index, true, default);
            var nameWords = await windows.ReviewAsync(name!, dictionary.Index, true, default);
            expect(nameWords is [{ Source: "天武", Reading: "てんむ" }, { Source: "の", RangeOnly: true }, { Source: "才" }] &&
                nameWords[0].Candidates[0] == "天武" && nameWords[0].Candidates.Contains("天賦") &&
                nameWords[0].Candidates.Contains("天夢"), "a personal group retains the name and the manual expression choice");
            dictionary.Replace([..Fragments, new(["実験用"], "じっさい")]);
            var fixedPlan = await controller.AutomaticAsync("実際には", dictionary.Index, true, default);
            var fixedWords = await windows.ReviewAsync(fixedPlan!, dictionary.Index, true, default);
            expect(CorrectionDictionary.Compose(fixedPlan!.Text, fixedWords, new int[fixedWords.Length]) == "実験用には",
                "a fixed whole reading takes precedence over a learned suffix");

            dictionary.Replace([..Fragments, new(["天気予", "天気よ"]), new(["天気", "転記"]), new(["予報", "予防"])]);
            var forecast = await windows.TranscriptionAsync("天気予報", dictionary.Index, null, default);
            expect(forecast.Slots is [{ Source: "天気" }, { Source: "予報" }],
                "a longer partial match cannot hide either whole word");

            // Simulate two STA calls that have not returned yet. Review must
            // use precisely the boundaries available at insertion time.
            var readers = (SemaphoreSlim)typeof(WindowsCandidates).GetField("readers",
                BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(windows)!;
            await readers.WaitAsync();
            await readers.WaitAsync();
            try
            {
                var limited = await windows.TranscriptionAsync("実際には国際交流。才能を学ぶ。", dictionary.Index, null, default);
                expect(limited.Slots.Count == 0, "unavailable readings cannot expose suffixes, prefixes or inflections");
                var digitOnly = await windows.TranscriptionAsync("3から始まり3.14で終わる。", digits, null, default);
                expect(await windows.ReviewAsync(digitOnly, digits, true, default) is [{ Start: 0, Source: "3", Reading: "さん" }],
                    "the first digit stays selectable when Windows analysis is unavailable");
                dictionary.Replace([..Fragments, new(["実才", "実際"], "じっさい"),
                    new(["生物", "ナマモノ"], "せいぶつ", "なまもの")]);
                limited = await windows.TranscriptionAsync("実才には、生物。", dictionary.Index, null, default);
                var fallback = await windows.ReviewAsync(limited, dictionary.Index, true, default);
                expect(fallback is [{ Source: "実才", Reading: "じっさい" }, { Source: "生物", Reading: "" }] &&
                    dictionary.TryLearn([new(fallback[0].Reading, fallback[0].Source, "実祭")]) &&
                    dictionary.Index.Candidates("じっさい", "") is ["実才", "実際", "実祭"] &&
                    dictionary.Index.Candidates("さい", "") is ["際", "才"],
                    "only a unique, explicit whole-word reading can be learned after timeout");
                dictionary.Replace([new(["天武", "天夢"], "てんむ")]);
                var unparsed = await windows.TranscriptionAsync("天武の才", dictionary.Index, null, default);
                var menu = await windows.ReviewAsync(unparsed, dictionary.Index, true, default);
                expect(menu is [{ Source: "天武", Candidates: ["天武", "天夢"] }],
                    "a missing Windows analysis keeps a registered name at the start of the transcript");
            }
            finally { readers.Release(2); }
        }
        finally { dictionary.Replace(original); }
    }

    internal static async Task<string> RankAsync(DictationController controller, string text, bool japanese = true)
    {
        controller.Dictionary.Refresh();
        var plan = await controller.AutomaticAsync(text, controller.Dictionary.Index, japanese, CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(2));
        return plan == null ? text : CorrectionDictionary.Compose(plan.Text, plan.Slots, plan.Ranks.Select(r => r[0]).ToArray());
    }

    // Run after registering 使用/仕様 but before learning 震度/深度. Hold the Windows lookup
    // cache so the STA cannot unwind on cancellation. No controller task is faked.
    internal static async Task RunAsync(DictationController controller, Action<bool, string> expect)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        Task<string> Decide(string text) => RankAsync(controller, text);

        // Delay the real first pass beyond the Windows timeout.
        var workers = (SemaphoreSlim)typeof(DictationController).GetField("registeredWorkers", flags)!.GetValue(controller)!;
        await workers.WaitAsync();
        await workers.WaitAsync();
        Task<string> queued;
        try
        {
            queued = Decide("このさきのはしのぶぶんにははしがかかってそのさきにはしやさんがうってます。");
            await Task.Delay(320);
        }
        finally { workers.Release(2); }
        expect(await queued == "この先の端の部分には橋がかかってその先に箸屋さんが売ってます。",
            "time waiting for local inference does not expire kana restoration");

        var candidates = (WindowsCandidates)typeof(DictationController).GetField("candidates", flags)!.GetValue(controller)!;
        var cache = (Dictionary<string, Task<IReadOnlyList<string>>>)typeof(WindowsCandidates)
            .GetField("lookups", flags)!.GetValue(candidates)!;
        var forms = await candidates.Lookup("かみ");
        var plan = await candidates.TranscriptionAsync("神に文字を書く。", controller.Dictionary.Index, null, default);
        var model = await (Task<SpellingModel?>)typeof(DictationController).GetField("spelling", flags)!.GetValue(controller)!;
        using (var deadline = new CancellationTokenSource(TimeSpan.FromMilliseconds(250)))
        {
            async Task<IReadOnlyList<string>> Slow() { await Task.Delay(135).ConfigureAwait(false); return forms; }
            lock (cache) cache["かみ"] = Slow();
            var ranked = await candidates.RefineAsync(model!, plan, controller.Dictionary.Index,
                deadline.Token, candidatesReady: () => deadline.CancelAfter(Timeout.Infinite));
            expect(CorrectionDictionary.Compose(plan.Text, ranked.Slots, ranked.Ranks.Select(r => r[0]).ToArray()) == "紙に文字を書く。",
                "a candidate arriving within the Windows deadline participates in context scoring");
        }
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var holder = Task.Run(() =>
        {
            lock (cache)
            {
                entered.SetResult();
                release.Wait();
            }
        });

        Task<string> recovery;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
            var watch = Stopwatch.StartNew();
            var restored = await Decide("あしたのかいぎのしりょうをじゅんびしてください。");
            expect(restored == "明日の会議の資料を準備してください。"
                && watch.ElapsedMilliseconds is >= 200 and < 500, $"kana result survives a stalled Windows lookup ({watch.ElapsedMilliseconds} ms)");

            var saved = controller.Dictionary.Entries;
            controller.Dictionary.Replace(Fragments);
            try
            {
                expect(await Decide("実際には天賦の才を持つ。") == "実際には天賦の才を持つ。",
                    "a stalled Windows lookup cannot expose partial matches");
            }
            finally { controller.Dictionary.Replace(saved); }

            int corrected = 0;
            for (int i = 0; i < 7; i++)
                if (await Decide("使用書") == "仕様書") corrected++;
            expect(corrected == 7, $"{corrected}/7 fresh spelling decisions while the expired lookup is still blocked");

            const string heard = "震度モデルを使います。";
            var delayed = await Decide(heard);
            expect(delayed == heard && await Decide("使用書") == "仕様書",
                "multiple stalled lookups cannot starve registered choices or reuse an earlier result");
            using var cancel = new CancellationTokenSource();
            var interrupted = controller.AutomaticAsync(heard, controller.Dictionary.Index, true, cancel.Token);
            cancel.Cancel();
            var partial = await interrupted.WaitAsync(TimeSpan.FromSeconds(2));
            expect(partial == null || partial.Text == heard && partial.Slots.Count == 0,
                "cancelled lookup returns at most the registered pass for this utterance");
            recovery = Decide(heard);
        }
        finally
        {
            release.Set();
            await holder;
        }
        expect(await recovery == "深度モデルを使います。",
            "a new dictation can use Windows candidates as soon as the old calls unwind");
    }
}
