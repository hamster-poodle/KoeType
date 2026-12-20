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

    // Registered choices already carry the reading analysis, including an
    // empty analysis after a timeout. Never retry that call during insertion.
    public Task<SpellingPlan> RefineAsync(SpellingModel model, SpellingPlan plan, SpellingIndex dictionary,
        CancellationToken cancellation, bool restoredKana = false, Action? candidatesReady = null)
    {
        string text = plan.Text;
        if (text.Length is < 3 or > 2048 || !text.Any(c => c is >= 'ぁ' and <= 'ゖ' or >= 'ァ' and <= 'ヺ'))
            return Task.FromResult(plan);
        return Task.Run(() => Refine(model, plan, dictionary, cancellation, restoredKana, candidatesReady), cancellation);
    }

    // Carry the analysis only with this result. If Space opens the list, it
    // must see the same boundaries and readings that the scorer used.
    sealed record AnalyzedPlan(string Text, IReadOnlyList<Slot> Slots, int[][] Ranks, List<Morph> Words)
        : SpellingPlan(Text, Slots, Ranks);

    // Improve a transcription in place, not by converting the entire sentence
    // back from kana. All spans (including the registered choices) refer to the
    // original UTF-16 text, so replacements never move or re-match each other.
    async Task<SpellingPlan> Refine(SpellingModel model, SpellingPlan plan, SpellingIndex dictionary,
        CancellationToken cancellation, bool restoredKana, Action? candidatesReady)
    {
        string text = plan.Text;
        cancellation.ThrowIfCancellationRequested();
        if (plan is not AnalyzedPlan { Words: { Count: > 0 } words }) return plan;

        var edits = plan.Slots.Select((slot, i) => (Slot: slot, Rank: plan.Ranks[i])).ToList();
        var queries = new List<(int Start, string Source, string Preferred, Task<IReadOnlyList<string>> Options)>();
        int at = 0;
        foreach (var head in words)
        {
            cancellation.ThrowIfCancellationRequested();
            int start = at;
            at += head.Value.Length;
            if (!head.StartsPhrase || !head.Common || head.Value[0] is < '一' or > '鿿') continue;
            string kana = head.Reading;
            if (kana.Length is < 2 or > 16 || !Kana(kana)) continue;
            string source = head.Value;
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
            // The controller owns the Windows deadline. A separate shorter
            // wait used to drop valid replies while that deadline was open.
            await Task.WhenAll(queries.Select(q => q.Options)).WaitAsync(cancellation).ConfigureAwait(false);
            candidatesReady?.Invoke();
            cancellation.ThrowIfCancellationRequested();
            List<Slot> slots = [];
            foreach (var q in queries)
            {
                var options = q.Options.Result;
                if (!options.Contains(q.Source))
                {
                    // MS-IME may read a misheard compound as one word but
                    // offer only its correct spelling (使用書 → 仕様書).
                    // Require an attested whole-word candidate and a matching
                    // multi-character correction; never edit a fragment.
                    if (q.Source.Length < 3 || options is not [var whole] || whole.Length != q.Source.Length ||
                        !dictionary.FindMatches(q.Source).Any(m => m.Source.Length >= 2 && m.Candidates.Any(c =>
                            q.Source[..m.Start] + c + q.Source[(m.Start + m.Source.Length)..] == whole))) continue;
                }
                if (Homophones(q.Start, q.Source, q.Preferred, options) is { } slot) slots.Add(slot);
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
