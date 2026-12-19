#if WINDOWS
namespace Hamster.Spelling;

// Source and Start are always in the recognition, even when the AI chose a
// different length. ReviewAsync puts the initial spelling first, before the
// user opens the word's menu.
public sealed record ReviewWord(int Start, string Source, IReadOnlyList<string> Candidates,
    string Reading, bool Prompt = false) : Slot(Start, Source, Candidates)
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

    public Task<ReviewWord[]> ReviewAsync(SpellingPlan plan, SpellingIndex dictionary,
        bool japanese, CancellationToken cancellation) =>
        !japanese || plan is AnalyzedPlan
            ? Task.Run(() => Review(plan, dictionary, japanese, cancellation), cancellation)
            : OnSta(() => Review(plan, dictionary, japanese, cancellation), cancellation);

    static ReviewWord[] Review(SpellingPlan plan, SpellingIndex dictionary, bool japanese, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var (text, slots, ranks) = plan;
        List<Morph> words = [];
        if (japanese && plan is AnalyzedPlan analyzed) words = analyzed.Words;
        else if (japanese)
        {
            try
            {
                using var language = new WindowsJapanese();
                words = language.Readings(text);
            }
            catch (Exception) { /* Personal spellings still work without MS-IME. */ }
        }
        int[] offsets = new int[words.Count + 1];
        for (int n = 0; n < words.Count; n++) offsets[n + 1] = offsets[n] + words[n].Value.Length;
        string Reading(int start, int end)
        {
            int first = Array.BinarySearch(offsets, start), last = Array.BinarySearch(offsets, end);
            if (first < 0 || last < 0) return "";
            string key = string.Concat(words.GetRange(first, last - first).Select(w => w.Reading));
            return Kana(key) ? key : "";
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
                // A personal reading may be a compound the speech recognizer
                // wrote in a different script. Match the longest whole words.
                string key = head.Reading;
                var personal = dictionary.Candidates(key, head.Value);
                string prefix = key;
                for (int j = i; j < words.Count && offsets[j + 1] <= limit &&
                    prefix.Length < dictionary.LongestReading && Kana(words[j].Reading); j++)
                {
                    prefix += words[j].Reading;
                    if (dictionary.Candidates(prefix, "") is not { } match) continue;
                    personal = match;
                    key = prefix;
                    i = j + 1;
                }
                // Keep particles outside a noun and inflections with the stem,
                // just like the IME. Do not cut through a registered spelling.
                if (personal == null && !head.IsNoun)
                {
                    while (i < words.Count && !words[i].StartsPhrase && offsets[i + 1] <= limit)
                        key += words[i++].Reading;
                    if (!Kana(key)) continue;
                }
                string source = text[start..offsets[i]];
                if (personal is { Length: 1 }) result.Add(new(start, source, personal, ""));
                else result.Add(new(start, source, personal == null ? [source] : new[] { source }.Union(personal).ToArray(), key));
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
            string reading = Reading(slot.Start, cursor);
            var registered = dictionary.Candidates(reading, slot.Source);
            // A confident choice has a singleton rank, not a singleton list.
            // Keep ranked personal choices ahead of the remaining homophones.
            var forms = rank.Select(p => slot.Candidates[p]).Union(registered ?? [])
                .Union(slot.Candidates).ToArray();
            result.Add(new(slot.Start, slot.Source, forms, reading, rank.Length > 1));
        }
        return result.ToArray();
    }
}
#endif
