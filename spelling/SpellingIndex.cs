namespace Hamster.Spelling;

// Snapshot the registered groups before dispatch. Matches are literal, longest
// first, and never reconsider a spelling after replacing it.
public sealed class SpellingIndex
{
    readonly Dictionary<string, string[]> owner = new(StringComparer.Ordinal);
    readonly Dictionary<string, string[]> readings = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<IReadOnlyList<string>, string> uniqueReadings = new();
    readonly string[] longestFirst;
    public IReadOnlyList<string> LiteralKeys { get; }
    public int LongestKey { get; }
    internal int LongestReading { get; }

    public SpellingIndex(IEnumerable<IReadOnlyList<string>> groups) :
        this(groups.Select(forms => new WordGroup(forms.ToArray())).ToArray()) { }

    internal static SpellingIndex FromWords(WordGroup[] words) => new(words);

    SpellingIndex(WordGroup[] words)
    {
        foreach (var group in words)
        {
            foreach (string key in group.Readings) readings.Add(key, group.Forms);
            if (group.Alternatives)
            {
                if (group.Readings is [var key]) uniqueReadings.Add(group.Forms, key);
                foreach (string term in group.Forms)
                    if (term.Length != 0) owner.Add(term, group.Forms);
            }
        }
        foreach (var group in words)
        {
            // Voice corrections need no second registration even when the IME
            // split the name into several words or returned a different script.
            if (group.Alternatives)
            {
                foreach (var term in group.Forms)
                    if (term.Length > 0 && term.All(SpellingModel.Katakana))
                        readings.TryAdd(string.Concat(term.Select(c => c == 'ー' ? c : (char)(c - 0x60))), group.Forms);
            }
            else if (group.Forms.Length == 1)
            {
                foreach (string key in group.Readings.Where(k => !char.IsAsciiLetter(k[0])))
                {
                    string alias = string.Concat(key.Select(c => c == 'ー' ? c : (char)(c + 0x60)));
                    if (alias != group.Forms[0]) owner.TryAdd(alias, group.Forms);
                }
            }
        }
        // A learned pair such as に/2 must not turn individual digits into automatic edits.
        longestFirst = owner.Keys.Where(t => t is not [var c] || !char.IsDigit(c))
            .OrderByDescending(t => t.Length).ThenBy(t => t, StringComparer.Ordinal).ToArray();
        LiteralKeys = readings.Keys.Where(k => char.IsAsciiLetter(k[0])).OrderByDescending(k => k.Length).ToArray();
        LongestReading = readings.Keys.Select(k => k.Length).DefaultIfEmpty().Max();
        LongestKey = Math.Max(LongestReading, longestFirst.FirstOrDefault()?.Length ?? 0);
    }

    // The IME supplies whole morphemes, including their reading. Never turn
    // directly typed English into a phonetic match.
    public string[]? Candidates(string reading, string display) =>
        readings.TryGetValue(reading, out var forms) ? forms :
        reading.Length > 0 && !char.IsAsciiLetter(reading[0]) ? owner.GetValueOrDefault(display) : null;

    internal string? FixedForm(string reading) =>
        readings.TryGetValue(reading, out var forms) && forms.Length == 1 ? forms[0] : null;

    // Only a unique registered reading can override a missing or ambiguous
    // Windows reading. A katakana spelling alone is not a reading.
    internal string ExplicitReading(Slot slot) => uniqueReadings.GetValueOrDefault(slot.Candidates, "");

    public IReadOnlyList<Slot> FindMatches(string text) => FindMatches(text, null);

    internal IReadOnlyList<Slot> FindMatches(string text, Func<int, int, bool>? wholeWord)
    {
        if (owner.Count == 0 || text.Length == 0) return [];
        var found = new List<Slot>();
        for (int i = 0; i < text.Length;)
        {
            string? match = null;
            foreach (string term in longestFirst)
            {
                if (!text.AsSpan(i).StartsWith(term, StringComparison.Ordinal) ||
                    wholeWord != null && !wholeWord(i, i + term.Length)) continue;
                match = term;
                break;
            }
            if (match == null) { i++; continue; }
            var forms = owner[match];
            // A fixed reading applies to an entire katakana word only.
            if (forms.Length > 1 || !((i > 0 && SpellingModel.Katakana(text[i-1])) ||
                (i+match.Length < text.Length && SpellingModel.Katakana(text[i+match.Length]))))
                found.Add(new Slot(i, match, forms) { Fixed = forms.Length == 1 });
            i += match.Length;
        }
        return found;
    }
}
