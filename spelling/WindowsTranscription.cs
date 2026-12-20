#if WINDOWS
using System.Collections.Concurrent;

namespace Hamster.Spelling;

public sealed partial class WindowsCandidates : IDisposable
{
    // Reuse the IME on its owning STA. Opening and closing it for each
    // utterance competes with the Space-list API for the same Windows data.
    // A second worker is needed only when an earlier call is still running.
    readonly SemaphoreSlim readers = new(2, 2);
    readonly BlockingCollection<Reading> requests = new();
    int workers;

    sealed record Reading(string Text, bool ConvertKana, CancellationToken Token, TaskCompletionSource<List<Morph>> Result);

    public void Dispose() => requests.CompleteAdding();

    void ReadLoop()
    {
        WindowsJapanese? language = null;
        try
        {
            foreach (var request in requests.GetConsumingEnumerable())
            {
                List<Morph> words = [];
                try
                {
                    if (!request.Token.IsCancellationRequested)
                    {
                        language ??= new WindowsJapanese();
                        words = request.ConvertKana ? language.Convert(request.Text) : language.Readings(request.Text);
                    }
                }
                catch (Exception) { /* Optional Japanese language feature. */ }
                readers.Release();
                request.Result.SetResult(words);
            }
        }
        finally
        {
            try { language?.Dispose(); }
            catch (Exception) { /* COM server shut down. */ }
        }
    }

    async Task<List<Morph>> ReadWordsAsync(string text, CancellationToken cancellation, bool convertKana = false)
    {
        if (!readers.Wait(0, cancellation)) return [];
        var done = new TaskCompletionSource<List<Morph>>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (requests)
        {
            if (workers < 2 - readers.CurrentCount)
            {
                var worker = new Thread(ReadLoop) { IsBackground = true, Name = "Japanese transcription" };
                worker.SetApartmentState(ApartmentState.STA);
                worker.Start();
                workers++;
            }
            requests.Add(new(text, convertKana, cancellation, done));
        }
        // The first read after a spellings lookup can reopen the Japanese
        // dictionary. Unlike optional suggestions, this supplies every word
        // boundary, including the user's fixed readings. Allow for a cold
        // open under load, but still release the caller if COM stops responding.
        try { return await done.Task.WaitAsync(TimeSpan.FromMilliseconds(750), cancellation).ConfigureAwait(false); }
        catch (TimeoutException) { return []; } // The STA retains its permit until the call returns.
    }

    static bool Han(char c) => c is >= '一' and <= '鿿' or '々' or >= '\u3400' and <= '\u4dbf' or >= '\uf900' and <= '\ufaff';
    static bool Hira(char c) => c is >= 'ぁ' and <= 'ゖ' or 'ー';

    // Only use script transitions if the analyzer is unavailable. In
    // particular neither end of 実際, 才能 or a katakana name may be clipped.
    static bool ScriptBoundary(string text, int at)
    {
        if (at == 0 || at == text.Length) return true;
        char left = text[at - 1], right = text[at];
        return !(Han(left) && Han(right) ||
            Hira(left) && Hira(right) ||
            SpellingModel.Katakana(left) && SpellingModel.Katakana(right) ||
            char.IsSurrogatePair(left, right));
    }

    // The same spans go to the model, the inserted text, the review menu and
    // learning. Reject partial matches *before* choosing the longest spelling.
    public async Task<SpellingPlan> TranscriptionAsync(string text, SpellingIndex dictionary,
        SpellingModel? model, CancellationToken cancellation)
    {
        // Use the keyboard's full parse for this phonetic ambiguity, even in
        // short utterances. It can distinguish 天賦の才 from 添付の際 and
        // 回転部のサイズ. Never reconvert an already transcribed name.
        bool convertKana = WindowsJapanese.PhoneticExpression(text);
        List<JapaneseKana.Word>? decoded = null;
        if (!convertKana && model?.DecodeKana(text, cancellation) is { } restored) (text, decoded) = restored;
        var parsed = await ReadWordsAsync(text, cancellation, convertKana).ConfigureAwait(false);
        cancellation.ThrowIfCancellationRequested();
        if (convertKana && parsed.Count != 0) text = string.Concat(parsed.Select(w => w.Value));
        return Transcription(text, dictionary, model, parsed, decoded, cancellation);
    }

    static SpellingPlan Transcription(string text, SpellingIndex dictionary, SpellingModel? model,
        List<Morph> parsed, List<JapaneseKana.Word>? decoded, CancellationToken cancellation)
    {
        // A kana decoder entry can span a whole expression (会議の資料).
        // Keep its internal kanji together, but retain separate nouns around
        // particles and the decoder's own noun/suffix boundary (橋 + 屋さん).
        var inside = new bool[text.Length + 1];
        if (decoded != null)
            foreach (var word in decoded)
                for (int p = word.Start + 1; p < word.End; p++) inside[p] = true;
        List<Morph> units = [];
        int at = 0;
        for (int i = 0; i < parsed.Count;)
        {
            var head = parsed[i++];
            int start = at;
            at += head.Value.Length;
            string key = head.Reading;
            while (i < parsed.Count)
            {
                var next = parsed[i];
                bool compound = Han(text[at - 1]) && Han(text[at]) &&
                    (inside[at] || !next.StartsPhrase ||
                     decoded == null && parsed[i - 1].Value.Length == 1 && next.Value.Length == 1);
                if (!compound && (head.IsNoun || next.StartsPhrase)) break;
                key += next.Reading;
                at += next.Value.Length;
                i++;
            }
            units.Add(head with { Reading = key, Value = text[start..at] });
        }

        // A long personal reading must win before any shorter literal at
        // the same position, without cutting into the next word's inflection.
        var cuts = new Dictionary<int, Morph>();
        var unknown = new bool[text.Length + 1];
        List<Morph> words = [];
        at = 0;
        for (int i = 0; i < units.Count;)
        {
            var head = units[i++];
            int start = at;
            at += head.Value.Length;
            string key = head.Reading, prefix = key;
            for (int j = i; j < units.Count && prefix.Length < dictionary.LongestReading && Kana(units[j].Reading); j++)
            {
                prefix += units[j].Reading;
                if (dictionary.Candidates(prefix, "") == null) continue;
                key = prefix;
                while (i <= j) at += units[i++].Value.Length;
            }
            var word = head with { Reading = key, Value = text[start..at] };
            words.Add(word);
            cuts[start] = word;
            // IFELanguage can fail on just one chunk of a sentence.
            if (key == word.Value && key.Any(Han)) Array.Fill(unknown, true, start, at - start);
        }

        bool Boundary(int p) => p == text.Length || cuts.ContainsKey(p) ||
            (words.Count == 0 || unknown[p]) && !inside[p] && ScriptBoundary(text, p);
        bool Whole(int start, int end)
        {
            if ((words.Count == 0 || unknown[start]) && start > 0 && Han(text[start - 1]) && Hira(text[start])) return false;
            return Boundary(start) && Boundary(end);
        }
        // Ordinary single-kanji pairs use the same contextual homophone
        // comparison as typing. A masked character alone tends to select
        // the more common form even without context (才 → 際).
        bool Compare(Slot slot)
        {
            if (slot.Fixed) return true;
            if (slot.Source.Length == 1 && (words.Count == 0 || unknown[slot.Start])) return false;
            if (cuts.TryGetValue(slot.Start, out var word) && word.Value == slot.Source)
            {
                if (word.InExpression) return false;
                if (decoded == null && word.IsNoun && word.Common && slot.Source.Length == 1 &&
                    slot.Candidates.All(c => c.Length == 1 && Han(c[0]))) return false;
            }
            return true;
        }
        var matches = dictionary.FindMatches(text, Whole).ToList();
        // Fixed readings need neither a model nor a second Windows lookup.
        // A longer registered literal spanning this word keeps precedence.
        foreach (var (start, word) in cuts)
        {
            if (!Kana(word.Reading) || dictionary.FixedForm(word.Reading) is not { } form) continue;
            int end = start + word.Value.Length;
            if (matches.Any(m => m.Start < end && m.Start + m.Source.Length > start &&
                (m.Start < start || m.Start + m.Source.Length > end))) continue;
            matches.RemoveAll(m => m.Start >= start && m.Start < end);
            matches.Add(new Slot(start, word.Value, [form]) { Fixed = true });
        }
        matches.Sort((a, b) => a.Start.CompareTo(b.Start));
        var compare = matches.Where(Compare).ToArray();
        var ranked = compare.Length == 0 ? null : model?.Choose(text, compare, decoded, cancellation);
        int rank = 0;
        var ranks = matches.Select(s => ranked != null && rank < compare.Length && ReferenceEquals(s, compare[rank])
            ? ranked[rank++] : [s.Fixed ? 0 : s.Candidates.Index().First(c => c.Item == s.Source).Index]).ToArray();
        return new AnalyzedPlan(text, matches, ranks, words);
    }
}
#endif
