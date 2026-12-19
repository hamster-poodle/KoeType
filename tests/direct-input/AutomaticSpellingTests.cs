using System;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Hamster.Spelling;
using KoeType.Desktop;

internal static class AutomaticSpellingTests
{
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

        var candidates = typeof(DictationController).GetField("candidates", flags)!.GetValue(controller);
        var cache = typeof(WindowsCandidates).GetField("lookups", flags)!.GetValue(candidates)!;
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
