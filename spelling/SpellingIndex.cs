namespace KoeType.Spelling;

// Snapshot the registered groups before dispatch. Matches are literal, longest
// first, and never reconsider a spelling after replacing it.
public sealed class SpellingIndex
{
    readonly Dictionary<string, IReadOnlyList<string>> owner = new(StringComparer.Ordinal);
    readonly string[] longestFirst;

    public SpellingIndex(IEnumerable<IReadOnlyList<string>> groups)
    {
        foreach (var group in groups)
            foreach (string term in group)
                if (term.Length != 0) owner.Add(term, group);
        longestFirst = owner.Keys.OrderByDescending(t => t.Length).ThenBy(t => t, StringComparer.Ordinal).ToArray();
    }

    public IReadOnlyList<Slot> FindMatches(string text)
    {
        if (owner.Count == 0 || text.Length == 0) return [];
        var found = new List<Slot>();
        for (int i = 0; i < text.Length;)
        {
            string? match = null;
            foreach (string term in longestFirst)
            {
                if (!text.AsSpan(i).StartsWith(term, StringComparison.Ordinal)) continue;
                match = term;
                break;
            }
            if (match == null) { i++; continue; }
            found.Add(new Slot(i, match, owner[match]));
            i += match.Length;
        }
        return found;
    }
}
