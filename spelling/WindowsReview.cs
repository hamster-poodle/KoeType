#if WINDOWS
namespace Hamster.Spelling;

// Source and Start are always in the recognition, even when the AI chose a
// different length. ReviewAsync puts the initial spelling first, before the
// user opens the word's menu.
public sealed record ReviewWord(int Start, string Source, IReadOnlyList<string> Candidates,
    string Reading) : Slot(Start, Source, Candidates)
{
    public bool RangeOnly { get; init; }
    public bool HasMenu { get; init; }
    public string? Before { get; init; } = Candidates[0];
    public bool Selectable => !RangeOnly && (Reading.Length != 0 || Candidates.Count > 1);
}

public sealed partial class WindowsCandidates
{
    public static string[] Exclamations => ["！", "❗", "❕", "‼️", "⁉️", "!"];

    static bool Kana(string key) => key.Length > 0 && key.All(c => c is >= 'ぁ' and <= 'ゖ' or 'ー');

    // Script shortcuts belong only to the menu, never to automatic ranking.
    // Keep the displayed spelling on the first page even for long lists.
    public static string[] Menu(string kana, string display, IEnumerable<string> personal, IReadOnlyList<string> windows)
    {
        // Windows splits かく + に and reads the transcribed 角 as かど.
        // Offer the dish on the whole span only; never rewrite a particle automatically.
        if (kana == "かくに" || display is "角に" or "角2" or "角２")
            personal = personal.Prepend("角煮");
        var forms = personal.Prepend(display);
        if (Kana(kana))
        {
            string katakana = string.Concat(kana.Select(c => c == 'ー' ? c : (char)(c + 0x60)));
            forms = forms.Prepend(katakana).Prepend(kana);
        }
        if (kana is "びっくり" or "びっくりまーく" or "かんたんふ") forms = forms.Concat(Exclamations);
        return forms.Concat(windows.Where(value => value.Length > 0)).Distinct(StringComparer.Ordinal).ToArray();
    }

    // Keep only the two scripts and the actual digit. Space wraps to hiragana.
    public static string[] DigitMenu(char digit) => WindowsJapanese.DigitReading(digit) is { } reading
        ? Menu(reading, digit.ToString(), [], []) : [];

    public async Task<string[]> ManualAsync(string kana, string display, IEnumerable<string>? personal = null)
    {
        if (display is [var digit] && WindowsJapanese.DigitReading(digit) == kana) return DigitMenu(digit);
        return Menu(kana, display, personal ?? [], await Lookup(kana).ConfigureAwait(false));
    }

    public async Task<ReviewWord[]> ReviewAsync(SpellingPlan plan, SpellingIndex dictionary,
        bool japanese, CancellationToken cancellation)
    {
        List<Morph> words = !japanese ? [] : plan is AnalyzedPlan analyzed ? analyzed.Words :
            ((AnalyzedPlan)await TranscriptionAsync(plan.Text, dictionary, null, cancellation).ConfigureAwait(false)).Words;
        return Review(plan, dictionary, words, japanese, cancellation);
    }

    static ReviewWord[] Review(SpellingPlan plan, SpellingIndex dictionary, List<Morph> words, bool japanese, CancellationToken cancellation)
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
            // A short utterance of かくに can acquire a final ん in recognition.
            if (source == "確認" && reading == "かくにん" && start == 0 && text.TrimEnd('。', '！', '？') == source)
                forms = [.. forms.Union(["角煮"])];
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
        void AddDigit(int at)
        {
            if (WindowsJapanese.DigitReading(text[at]) is { } reading && WindowsJapanese.IsolatedDigit(text, at))
            {
                string source = text[at].ToString();
                result.Add(new(at, source, [source], reading) { Before = null });
            }
        }
        int i = 0, cursor = 0;
        for (int n = 0; n <= slots.Count; n++)
        {
            int limit = n < slots.Count ? slots[n].Start : text.Length;
            // Digit boundaries don't require the Windows language service.
            if (japanese && words.Count == 0)
                for (int at = cursor; at < limit; at++) AddDigit(at);
            while (i < words.Count && offsets[i] < limit)
            {
                cancellation.ThrowIfCancellationRequested();
                int start = offsets[i];
                var head = words[i++];
                if (start < cursor || offsets[i] > limit) continue;
                string key = head.Reading, source = head.Value;
                if (source is [var c] && char.IsDigit(c))
                {
                    AddDigit(start);
                    continue;
                }
                if (!Kana(key)) continue;
                // Windows restarts the analysis after a digit, even for a particle.
                if (!head.StartsPhrase || start > 0 && char.IsDigit(text[start - 1]) &&
                    source is "を" or "に" or "の" or "と" or "で" or "は" or "が" or "も" or "へ")
                {
                    if (source == key)
                    {
                        for (int j = 0; j < source.Length; j++)
                        {
                            string part = source[j].ToString();
                            result.Add(new(start + j, part, [part], part) { RangeOnly = true });
                        }
                    }
                    else result.Add(new(start, source, [source], key) { RangeOnly = true });
                    continue;
                }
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
