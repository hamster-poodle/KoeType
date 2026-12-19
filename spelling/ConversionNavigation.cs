namespace Hamster.Spelling;

public enum ConversionKey { Left, Right, NextClause, PreviousClause, Space, PreviousCandidate }

public static class ConversionNavigation
{
    public static (int First, bool Multiple) Targets<T>(T[] words, Predicate<T> selectable)
    {
        int first = Array.FindIndex(words, selectable);
        return (first, first >= 0 && Array.FindIndex(words, first + 1, selectable) >= 0);
    }

    // Index is in the original array; -1 means no selection. Apply Delta only
    // after loading the full menu and locating the displayed spelling in it.
    public static (int Index, int Delta) Move<T>(T[] words, int active, ConversionKey key, Predicate<T> selectable)
    {
        var (first, multiple) = Targets(words, selectable);
        if (first < 0) return (-1, 0);
        bool entering = active < 0 || active >= words.Length || !selectable(words[active]);
        if (entering) active = first;

        int direction = key switch
        {
            ConversionKey.Left or ConversionKey.PreviousClause or ConversionKey.PreviousCandidate => -1,
            ConversionKey.Right or ConversionKey.NextClause or ConversionKey.Space => 1,
            _ => throw new ArgumentOutOfRangeException(nameof(key))
        };
        if (key is ConversionKey.Space or ConversionKey.PreviousCandidate)
            return (active, entering && multiple ? 0 : direction);
        if (key is ConversionKey.Left or ConversionKey.Right)
        {
            // Either arrow opens a single word before it starts cycling.
            if (!multiple) return (active, entering ? 0 : direction);
            // From the end caret, Right opens the first word; Left wraps to the last.
            if (entering && key == ConversionKey.Right) return (first, 0);
        }

        // Explicit clause keys always step from the current (initially first) word.
        do { active = Cycle(active, words.Length, direction); } while (!selectable(words[active]));
        return (active, 0);
    }

    public static int Cycle(int index, int count, int delta) =>
        index < 0 || index >= count ? -1 : (int)(((long)index + delta % count + count) % count);
}
