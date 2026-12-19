#if WINDOWS
using Windows.Data.Text;

namespace Hamster.Spelling;

// The IME, its Space list and the dictation post-processor all query the same
// Windows dictionary. Cache only readings, never a sentence or a chosen form.
public sealed partial class WindowsCandidates
{
    readonly Task<TextConversionGenerator?> dictionary = Task.Run(Prepare);
    readonly Dictionary<string, Task<IReadOnlyList<string>>> lookups = new();

    static async Task<TextConversionGenerator?> Prepare()
    {
        try
        {
            var generator = new TextConversionGenerator("ja-JP");
            if (generator.LanguageAvailableButNotInstalled) return null;
            _ = (await generator.GetCandidatesAsync("かな", 1)).ToArray();
            return generator;
        }
        catch (Exception) { return null; }
    }

    public Task Ready => dictionary;

    public Task<IReadOnlyList<string>> Lookup(string kana)
    {
        lock (lookups)
        {
            if (lookups.TryGetValue(kana, out var task)) return task;
            if (lookups.Count >= 256) lookups.Clear();
            return lookups[kana] = Task.Run<IReadOnlyList<string>>(async () =>
            {
                try
                {
                    if (await dictionary is { } generator)
                        return (await generator.GetCandidatesAsync(kana, 32)).ToArray();
                }
                catch (Exception) { /* A missing dictionary must not prevent typing or dictation. */ }
                lock (lookups) lookups.Remove(kana);
                return Array.Empty<string>();
            });
        }
    }

    // Personal groups can contain arbitrary spellings. Revisit a choice only
    // when it is itself an ordinary homophone returned for this reading.
    public static Slot? Homophones(int start, string source, string preferred, IReadOnlyList<string> forms)
    {
        if (preferred != source && (preferred.Length != source.Length ||
            !preferred.All(c => c is >= '一' and <= '鿿') || !forms.Contains(preferred))) return null;
        string[] candidates = [source, ..forms.Where(t => t != source)];
        return new Slot(start, source, candidates) { Preferred = Array.IndexOf(candidates, preferred) };
    }

    // IFELanguage cannot be marshalled to the thread pool's MTA. Use a short
    // lived STA per dictation, never the UI thread or the recording callback.
    public Task<SpellingPlan> RefineAsync(SpellingModel model, SpellingPlan plan, SpellingIndex dictionary,
        CancellationToken cancellation, bool restoredKana = false, Action? candidatesReady = null)
    {
        string text = plan.Text;
        if (text.Length is < 3 or > 2048 || !text.Any(c => c is >= 'ぁ' and <= 'ゖ' or >= 'ァ' and <= 'ヺ'))
            return Task.FromResult(plan);
        return OnSta(() => Refine(model, plan, dictionary, cancellation, restoredKana, candidatesReady), cancellation);
    }

    static Task<T> OnSta<T>(Func<T> action, CancellationToken cancellation)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var worker = new Thread(() =>
        {
            try { done.SetResult(action()); }
            catch (OperationCanceledException) { done.SetCanceled(cancellation); }
            catch (Exception ex) { done.SetException(ex); }
        }) { IsBackground = true, Name = "Japanese transcription" };
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
        return done.Task;
    }

    // Carry the analysis only with this result. If Space opens the list, it
    // must see the same boundaries and readings that the scorer used.
    sealed record AnalyzedPlan(string Text, IReadOnlyList<Slot> Slots, int[][] Ranks, List<Morph> Words)
        : SpellingPlan(Text, Slots, Ranks);

    // Improve a transcription in place, not by converting the entire sentence
    // back from kana. All spans (including the registered choices) refer to the
    // original UTF-16 text, so replacements never move or re-match each other.
    SpellingPlan Refine(SpellingModel model, SpellingPlan plan, SpellingIndex dictionary,
        CancellationToken cancellation, bool restoredKana, Action? candidatesReady)
    {
        string text = plan.Text;
        cancellation.ThrowIfCancellationRequested();
        List<Morph> words;
        try
        {
            using var japanese = new WindowsJapanese();
            words = japanese.Readings(text);
        }
        catch (Exception) { return plan; } // Optional Japanese language feature.

        var edits = plan.Slots.Select((slot, i) => (Slot: slot, Rank: plan.Ranks[i])).ToList();
        var queries = new List<(int Start, string Source, string Preferred, Task<IReadOnlyList<string>> Options)>();
        int at = 0;
        for (int i = 0; i < words.Count;)
        {
            cancellation.ThrowIfCancellationRequested();
            int start = at;
            var head = words[i];
            // A fixed reading can cover multiple words, including a compound
            // containing a shorter registered pair. Respect both boundaries.
            string key = "";
            int through = i;
            string? fixedForm = null;
            for (int j = i; j < words.Count && key.Length < dictionary.LongestFixed; j++)
            {
                var word = words[j];
                if (!word.Reading.All(c => c is >= 'ぁ' and <= 'ゖ' or 'ー')) break;
                key += word.Reading;
                if (dictionary.FixedForm(key) is not { } form) continue;
                fixedForm = form;
                through = j + 1;
            }
            if (fixedForm != null)
            {
                while (i < through) at += words[i++].Value.Length;
                if (edits.Any(e => e.Slot.Start < at && e.Slot.Start + e.Slot.Source.Length > start &&
                    (e.Slot.Start < start || e.Slot.Start + e.Slot.Source.Length > at))) continue;
                edits.RemoveAll(e => e.Slot.Start >= start && e.Slot.Start < at);
                edits.Add((new Slot(start, text[start..at], [fixedForm]) { Fixed = true }, [0]));
                continue;
            }
            at += head.Value.Length;
            i++;
            if (!head.StartsPhrase || !head.Common || head.Value[0] is < '一' or > '鿿') continue;
            string kana = head.Reading;
            if (!head.IsNoun)
            {
                while (i < words.Count && !words[i].StartsPhrase)
                {
                    kana += words[i].Reading;
                    at += words[i++].Value.Length;
                }
            }
            if (kana.Length is < 2 or > 16 || !kana.All(c => c is >= 'ぁ' and <= 'ゖ' or 'ー')) continue;
            string source = text[start..at];
            string preferred = source;
            var edit = edits.Find(e => e.Slot.Start < at && e.Slot.Start + e.Slot.Source.Length > start);
            if (edit.Slot != null)
            {
                // The kana decoder also knows the original compound and suffix
                // boundaries. Do not replace its decisions with a second guess.
                if (restoredKana || !head.IsNoun || edit.Slot.Start != start || edit.Slot.Source != source ||
                    edit.Slot.Fixed || edit.Rank is not [var pick]) continue;
                preferred = edit.Slot.Candidates[pick];
            }
            if (queries.Count < 16) queries.Add((start, source, preferred, Lookup(kana)));
        }

        if (queries.Count != 0)
        {
            Task.WhenAll(queries.Select(q => q.Options)).Wait(100, cancellation);
            candidatesReady?.Invoke();
            cancellation.ThrowIfCancellationRequested();
            List<Slot> slots = [];
            foreach (var q in queries)
            {
                if (!q.Options.IsCompletedSuccessfully || !q.Options.Result.Contains(q.Source)) continue;
                if (Homophones(q.Start, q.Source, q.Preferred, q.Options.Result) is { } slot) slots.Add(slot);
            }
            var closeCalls = new Dictionary<int, int>();
            if (model.ScoreHomophones(text, slots, cancellation, closeCalls) is { } picks)
            {
                for (int i = 0; i < picks.Length; i++)
                {
                    if (picks[i] == slots[i].Preferred)
                    {
                        // Never reopen a resolved personal choice. For a new
                        // tie, keep the recognition first until the user edits it.
                        if (closeCalls.TryGetValue(i, out int other) && !edits.Any(e => e.Slot.Start == slots[i].Start))
                            edits.Add((slots[i], [0, other]));
                        continue;
                    }
                    edits.RemoveAll(e => e.Slot.Start == slots[i].Start);
                    if (picks[i] != 0) edits.Add((slots[i], [picks[i]]));
                }
            }
        }
        edits.Sort((a, b) => a.Slot.Start.CompareTo(b.Slot.Start));
        return new AnalyzedPlan(text, edits.Select(e => e.Slot).ToArray(), edits.Select(e => e.Rank).ToArray(), words);
    }
}
#endif
