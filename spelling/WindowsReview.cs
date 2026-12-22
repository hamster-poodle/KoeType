#if WINDOWS
namespace Hamster.Spelling;

// Source and Start are always in the recognition, even when the AI chose a
// different length. ReviewAsync puts the initial spelling first, before the
// user opens the word's menu.
public sealed record ReviewWord(int Start, string Source, IReadOnlyList<string> Candidates,
    string Reading) : Slot(Start, Source, Candidates)
{
    public bool Selectable => Reading.Length != 0 || Candidates.Count > 1;
}

public sealed partial class WindowsCandidates
{
    public static string[] Exclamations => ["！", "❗", "❕", "‼️", "⁉️", "!"];

    static bool Kana(string key) => key.Length > 0 && key.All(c => c is >= 'ぁ' and <= 'ゖ' or 'ー');

    // Script shortcuts belong only to the menu, never to automatic ranking.
    // Keep the displayed spelling on the first page even for long lists.
    public static string[] Menu(string kana, string display, IEnumerable<string> personal, IReadOnlyList<string> windows)
    {
        var forms = personal.Prepend(display);
        if (Kana(kana))
        {
            string katakana = string.Concat(kana.Select(c => c == 'ー' ? c : (char)(c + 0x60)));
            forms = forms.Prepend(katakana).Prepend(kana);
        }
        if (kana is "びっくり" or "びっくりまーく" or "かんたんふ") forms = forms.Concat(Exclamations);
        return forms.Concat(windows.Where(value => value.Length > 0)).Distinct(StringComparer.Ordinal).ToArray();
    }

    public async Task<string[]> ManualAsync(string kana, string display, IEnumerable<string>? personal = null) =>
        Menu(kana, display, personal ?? [], await Lookup(kana).ConfigureAwait(false));

    public async Task<ReviewWord[]> ReviewAsync(SpellingPlan plan, SpellingIndex dictionary,
        bool japanese, CancellationToken cancellation)
    {
        List<Morph> words = !japanese ? [] : plan is AnalyzedPlan analyzed ? analyzed.Words :
            ((AnalyzedPlan)await TranscriptionAsync(plan.Text, dictionary, null, cancellation).ConfigureAwait(false)).Words;
        return Review(plan, dictionary, words, cancellation);
    }

    static ReviewWord[] Review(SpellingPlan plan, SpellingIndex dictionary, List<Morph> words, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var (text, slots, ranks) = plan;
        int[] offsets = new int[words.Count + 1];
        for (int n = 0; n < words.Count; n++) offsets[n + 1] = offsets[n] + words[n].Value.Length;
        string Reading(int start, int end)
        {
            int first = Array.BinarySearch(offsets, start), last = Array.BinarySearch(offsets, end);
            if (first < 0 || last < 0) return "";
            string key = string.Concat(words.GetRange(first, last - first).Select(w => w.Reading));
            return Kana(key) ? key : "";
        }
        // Keep a recognized proper name intact even if it already belongs
        // to a personal group. Offer the alternative only in this expression.
        ReviewWord Editable(int start, string source, string[] forms, string reading)
        {
            if (source == "天武" && !forms.Contains("天賦"))
            {
                int index = Array.BinarySearch(offsets, start);
                if (index >= 0 && index < words.Count && words[index].InExpression) forms = [.. forms, "天賦"];
            }
            return new(start, source, forms, reading);
        }

        // Preserve every automatic span (including a fixed expansion or a
        // multiword alias). Add ordinary words only in the gaps between them.
        List<ReviewWord> result = [];
        int i = 0, cursor = 0;
        for (int n = 0; n <= slots.Count; n++)
        {
            int limit = n < slots.Count ? slots[n].Start : text.Length;
            while (i < words.Count && offsets[i] < limit)
            {
                cancellation.ThrowIfCancellationRequested();
                int start = offsets[i];
                var head = words[i++];
                if (start < cursor || !head.StartsPhrase || !Kana(head.Reading) || offsets[i] > limit) continue;
                string key = head.Reading, source = head.Value;
                var personal = dictionary.Candidates(key, source);
                if (personal is { Length: 1 }) result.Add(new(start, source, personal, ""));
                else result.Add(Editable(start, source, personal == null ? [source] : new[] { source }.Union(personal).ToArray(), key));
            }
            if (n == slots.Count) break;
            var slot = slots[n];
            cursor = slot.Start + slot.Source.Length;
            var rank = ranks[n];
            string display = slot.Candidates[rank[0]];
            if (slot.Fixed)
            {
                result.Add(new(slot.Start, slot.Source, [display], ""));
                continue;
            }
            string reading = plan is AnalyzedPlan ? dictionary.ExplicitReading(slot) : "";
            if (reading.Length == 0) reading = Reading(slot.Start, cursor);
            var registered = dictionary.Candidates(reading, slot.Source);
            // A confident choice has a singleton rank, not a singleton list.
            // Keep ranked personal choices ahead of the remaining homophones.
            var forms = rank.Select(p => slot.Candidates[p]).Union(registered ?? [])
                .Union(slot.Candidates).ToArray();
            result.Add(Editable(slot.Start, slot.Source, forms, reading));
        }
        return result.ToArray();
    }
}
#endif
