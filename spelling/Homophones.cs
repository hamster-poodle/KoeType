namespace Hamster.Spelling;

public sealed partial class SpellingModel
{
    // Unlike an explicit correction group, a phonetic lookup can include
    // unrelated names, alternate segmentations, kana and symbols. Only compare
    // kanji with the same inflection. Index zero is the host's original text;
    // a prior personal choice is the fallback when the context is ambiguous.
    public int[]? ChooseHomophones(string text, IReadOnlyList<Slot> slots, CancellationToken cancellation = default,
        Action<int[]>? preview = null) => ScoreHomophones(text, slots, cancellation, null, preview);

    internal int[]? ScoreHomophones(string text, IReadOnlyList<Slot> slots, CancellationToken cancellation,
        Dictionary<int, int>? closeCalls, Action<int[]>? preview = null)
    {
        if (text.Length > 2048 || slots.Count > 128) return null;
        int cursor = 0;
        foreach (var s in slots)
        {
            if (s.Start < cursor || s.Source.Length == 0 || s.Start > text.Length - s.Source.Length ||
                !text.AsSpan(s.Start, s.Source.Length).SequenceEqual(s.Source) ||
                (uint)s.Preferred >= (uint)s.Candidates.Count || s.Candidates[0] != s.Source) return null;
            cursor = s.Start + s.Source.Length;
        }
        var result = slots.Select(s => s.Preferred).ToArray();
        var comparisons = new List<(int Index, int[] Forms, int Stem, int From, int To)>();
        var links = new List<(int Index, Slot Slot, int[] Forms)>();
        for (int i = 0; i < slots.Count; i++)
        {
            cancellation.ThrowIfCancellationRequested();
            var s = slots[i];
            int end = s.Start + s.Source.Length;
            int stem = s.Source.TakeWhile(Kanji).Count();
            if (stem == 0 || s.Source.Length > 16) continue;
            string ending = s.Source[stem..];
            if (!ending.All(c => c is >= 'ぁ' and <= 'ゖ')) continue;
            int[] forms = s.Candidates.Index().Where(c => c.Item.Length == s.Source.Length &&
                c.Item.EndsWith(ending, StringComparison.Ordinal) && c.Item.Take(stem).All(Kanji))
                .Select(c => c.Index).Take(32).ToArray();
            if (forms.Length < 2) continue;

            // Distant occurrences bias the masked model toward copying the
            // same spelling. Resolve strong local links first, so a long
            // utterance needn't be re-encoded for every repeated compound.
            int from = 0, to = text.Length;
            foreach (var other in slots)
            {
                if (other.Start == s.Start || !forms.Any(j => s.Candidates[j] == other.Source)) continue;
                if (other.Start < s.Start) from = other.Start + other.Source.Length;
                else { to = other.Start; break; }
            }
            bool repeated = from > 0 || to < text.Length;
            if (repeated || end < text.Length && Katakana(text[end])) links.Add((i, s, forms));
            comparisons.Add((i, forms, stem, from, to));
        }

        // A single small batch for all the local compounds. Publish strong
        // decisions before the more expensive whole-clause pass.
        var related = LinkedNouns(text, links, cancellation);
        List<int[]> rows = [];
        List<(int Row, int At)> positions = [];
        List<(int Index, int[] Forms, bool Repeated, Option[] Live, Option[] Complete)> tests = [];
        int width = 0;
        foreach (var item in comparisons)
        {
            cancellation.ThrowIfCancellationRequested();
            var (i, forms, stem, from, to) = item;
            var s = slots[i];
            bool repeated = from > 0 || to < text.Length;
            if (related.TryGetValue(i, out var link) && link.Margin >= (repeated ? 1 : 3))
            {
                result[i] = link.Pick;
                continue;
            }
            int end = s.Start + s.Source.Length;
            string ending = s.Source[stem..];
            // If BPE merges the stem and ending (使って), masking just 使
            // favors rarer split spellings (遣 + って). Compare intact words
            // when that boundary is not shared by all candidates.
            if (ending.Length > 0)
            {
                int length = Encode(s.Source).Length;
                forms = forms.Where(j => Encode(s.Candidates[j]).Length <= length).ToArray();
                if (forms.Length < 2) continue;
                var tail = Encode(ending);
                if (forms.Any(j => !Encode(s.Candidates[j]).AsSpan().EndsWith(tail)))
                {
                    ending = "";
                    stem = s.Source.Length;
                }
            }
            else if (stem >= 3)
            {
                // An invariant tail is context, not evidence for replacing
                // the rest of a word (e.g. 要注意 / 用注意).
                while (stem > 1 && forms.All(j => s.Candidates[j][stem - 1] == s.Source[stem - 1])) stem--;
                ending = s.Source[stem..];
            }

            // Keep the other ambiguous words visible. Compare the unfinished
            // clause and a complete sentence, so neither a leading space nor
            // a particular BPE split alone can decide the spelling.
            int begin = s.Start, finish = end;
            const string breaks = "、。！？!?,;\r\n";
            const int window = 9;
            while (begin > from && s.Start - begin < window && !breaks.Contains(text[begin - 1])) begin--;
            while (finish < to && finish - end < window && !breaks.Contains(text[finish])) finish++;
            if (begin == s.Start && finish == end) continue;
            string left = text[begin..s.Start], right = text[end..finish];
            var heads = forms.Select(j => Encode(s.Candidates[j][..stem])).ToArray();
            int start = rows.Count, pos = positions.Count;
            var live = Mask(rows, positions, [2, ..Encode(" " + left)], [..Encode(ending + right), 1], heads);
            var complete = Mask(rows, positions, [2, ..Encode(left)], [..Encode(ending + right + "。"), 1], heads);
            width = Math.Max(width, rows.Skip(start).Max(r => r.Length));
            if (rows.Count * width > 512 || positions.Count > 96)
            {
                rows.RemoveRange(start, rows.Count - start);
                positions.RemoveRange(pos, positions.Count - pos);
                break;
            }
            tests.Add((i, forms, repeated, live, complete));
        }
        if (tests.Count == 0) return result;
        cancellation.ThrowIfCancellationRequested();
        if (related.Count != 0) preview?.Invoke((int[])result.Clone());
        var score = Predict(rows, positions, tests.SelectMany(t => t.Live), true, cancellation: cancellation);
        links.Clear();
        foreach (var (i, forms, repeated, live, complete) in tests)
        {
            cancellation.ThrowIfCancellationRequested();
            var a = live.Select(score.Mean).ToArray();
            var b = complete.Select(score.Mean).ToArray();
            var ranks = Enumerable.Range(0, forms.Length).OrderByDescending(j => a[j] + b[j]).ToArray();
            int best = ranks[0], next = ranks[1];
            double lead = (a[best] - a[next] + b[best] - b[next]) / 2;
            // A small disagreement in one view is acceptable only with a
            // large combined margin. Inflections need stronger evidence.
            double tolerance = lead >= 4 ? 1 : 0;
            var slot = slots[i];
            // A repeated reading can deliberately contrast different kanji.
            // Don't collapse them on a weak or unlikely single-character guess.
            const double plausible = -4;
            if (slot.Source.Length == 1 && (Math.Max(a[best], b[best]) < plausible ||
                repeated && lead < 4 && Math.Max(a[0], b[0]) >= plausible))
                result[i] = 0;
            else if (lead < 2 && related.TryGetValue(i, out var link) && link.Margin >= 1) result[i] = link.Pick;
            else
            {
                if (lead < 2 && !related.ContainsKey(i)) links.Add((i, slot, forms));
                // Not enough evidence to replace a word is not itself a close
                // call. Both views must see a tie involving the transcription,
                // with two plausible readings of the same token length.
                if (closeCalls != null && (best == 0 || next == 0) &&
                    live[best].Tokens.Length == live[next].Tokens.Length &&
                    Math.Abs(a[best] - a[next]) <= CloseMargin && Math.Abs(b[best] - b[next]) <= CloseMargin &&
                    Math.Max(Math.Min(a[best], a[next]), Math.Min(b[best], b[next])) >= plausible)
                    closeCalls[i] = forms[best == 0 ? next : best];
                // Two individually common characters can outscore a familiar
                // whole word (食事 → 植 + 字) without supporting the new meaning.
                bool split = live[best].Tokens.Length > live[0].Tokens.Length &&
                    !slot.Source.Intersect(slot.Candidates[forms[best]]).Any();
                double required = slot.Source.Length > 1 && slot.Source.All(Kanji) ? 1.6 : 2;
                if (lead < (split ? 4 : required)) continue;
                int preferred = Array.IndexOf(forms, slot.Preferred);
                if (forms[best] == 0 ||
                    preferred >= 0 && a[best] + tolerance >= a[preferred] && b[best] + tolerance >= b[preferred])
                    result[i] = forms[best];
            }
        }
        foreach (var (i, link) in LinkedNouns(text, links, cancellation))
            if (link.Margin >= 1)
            {
                result[i] = link.Pick;
                closeCalls?.Remove(i);
            }
        return result;
    }

    static bool Kanji(char c) => c is >= '一' and <= '鿿';

    // For short compounds the missing noun itself can be hard to predict.
    // Invert the test: which spelling best predicts the adjoining noun?
    // Prefer the explicit modifier in XのY over a following compound in YZ.
    static (string Noun, bool Left)? Neighbor(string text, Slot slot, int[] forms)
    {
        if (slot.Source.Length < 2 || !slot.Source.All(Kanji) || forms.Length > 6 ||
            !forms.Any(j => slot.Candidates[j] != slot.Source && slot.Source.Intersect(slot.Candidates[j]).Any())) return null;
        int start = slot.Start, end = start + slot.Source.Length;
        int marker = text.AsSpan(0, start).EndsWith("から", StringComparison.Ordinal) ? 2 :
            start > 0 && text[start - 1] == 'の' ? 1 : 0;
        bool left = marker > 0 && start > marker && Kanji(text[start - marker - 1]);
        string noun;
        if (left)
        {
            int p = start - marker;
            while (p > 0 && Kanji(text[p - 1])) p--;
            noun = text[p..(start - marker)];
        }
        else
        {
            int p = end;
            while (p < text.Length && (Katakana(text[end]) ? Katakana(text[p]) : Kanji(text[p]))) p++;
            noun = text[end..p];
            if (noun.Length < 2) return null;
        }
        return noun.Length <= 8 ? (noun, left) : null;
    }

    Dictionary<int, (int Pick, double Margin)> LinkedNouns(string text,
        List<(int Index, Slot Slot, int[] Forms)> links, CancellationToken cancellation)
    {
        var results = new Dictionary<int, (int, double)>();
        List<int[]> rows = [];
        List<(int Row, int At)> positions = [];
        List<(int Index, Slot Slot, int[] Forms, Option[] Options)> tests = [];
        foreach (var (index, slot, forms) in links)
        {
            if (Neighbor(text, slot, forms) is not { } neighbor) continue;
            var target = Encode(neighbor.Noun);
            if (positions.Count + target.Length * forms.Length > 96) break;
            var options = new Option[forms.Length];
            for (int j = 0; j < forms.Length; j++)
            {
                var word = slot.Candidates[forms[j]];
                // Probe noun association as "XのY" (including a source XからY).
                // Keep the shared kanji suffix of each Y visible to the model.
                int[] before = neighbor.Left ? [2] : [2, ..Encode(word)];
                int[] after = neighbor.Left ? [..Encode("の"), ..word.SelectMany(c => Encode(c.ToString())), 1] : [1];
                options[j] = Mask(rows, positions, before, after, [target])[0];
            }
            tests.Add((index, slot, forms, options));
            if (tests.Count == 6) break;
        }
        if (tests.Count == 0) return results;
        var score = Predict(rows, positions, tests.SelectMany(t => t.Options), true, cancellation: cancellation);
        foreach (var (index, slot, forms, options) in tests)
        {
            var values = options.Select(score.Mean).ToArray();
            var order = Enumerable.Range(0, forms.Length).OrderByDescending(j => values[j]).ToArray();
            int best = order[0], pick = forms[best];
            if (slot.Source.Intersect(slot.Candidates[pick]).Any())
                results[index] = (pick, values[best] - values[order[1]]);
        }
        return results;
    }
}
