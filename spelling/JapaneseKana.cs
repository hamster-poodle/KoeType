using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Hamster.Spelling;

// Cohere can occasionally return an entire Japanese utterance as phonetic text.
// Decode only that case. Matching "はし" as a substring would also hit "私は仕事…".
internal sealed class JapaneseKana
{
    const int MaxWord = 16;
    readonly byte[] data;
    readonly int size, count, index;

    JapaneseKana(byte[] data)
    {
        this.data = data;
        size = IntAt(4);
        count = IntAt(8);
        index = 12 + size * size;
    }

    public static JapaneseKana? Load(string folder)
    {
        try
        {
            using var stream = File.OpenRead(Path.Combine(folder, "kana.bin"));
            if (stream.Length != 20270583) return null;
            var bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
            if (Convert.ToHexStringLower(SHA256.HashData(bytes)) !=
                "ca71d7f1b35fda3da106f002a340891db4a201b5c71e41a5bd62bfd0c29bedad") return null;
            return new JapaneseKana(bytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    static bool Kana(char c) => c is >= 'ぁ' and <= 'ゖ' or 'ー';

    public static bool Applies(string text, int minimum = 12)
    {
        if (text.Length < minimum || text.Length > 512) return false;
        int kana = 0;
        foreach (char c in text)
        {
            if (Kana(c)) kana++;
            else if (!char.IsWhiteSpace(c) && !"。、！？…「」『』（）.,!?".Contains(c)) return false;
        }
        return kana >= minimum;
    }

    int IntAt(int p) => BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(p));
    int ShortAt(int p) => BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(p));
    int Link(int right, int left) => data[12 + right * size + left] * 64;

    // The byte array is indexed by ordinal reading; no per-word strings or
    // managed objects are needed to load the dictionary.
    (int Start, int End) Lookup(ReadOnlySpan<char> key)
    {
        int lo = 0, hi = count;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            int p = IntAt(index + 4 * mid);
            int length = data[p] * 2;
            int cmp = key.SequenceCompareTo(MemoryMarshal.Cast<byte, char>(data.AsSpan(p + 1, length)));
            if (cmp == 0) return (p + 1 + length, IntAt(index + 4 * (mid + 1)));
            if (cmp > 0) lo = mid + 1;
            else hi = mid;
        }
        return default;
    }

    sealed record PathNode(int Cost, int Offset, bool Suffix, PathNode? Previous);
    internal record struct Word(int Start, int End, bool Suffix);

    // Viterbi over the readings, retaining the cheapest path per outgoing
    // part of speech. Backtrack only after seeing the entire phrase.
    void Decode(ReadOnlySpan<char> phrase, StringBuilder result, List<Word> words)
    {
        if (phrase.Length < 4) { result.Append(phrase); return; }
        var paths = new Dictionary<int, PathNode>[phrase.Length + 1];
        for (int i = 0; i < paths.Length; i++) paths[i] = new();
        paths[0][0] = new(0, 0, false, null);
        for (int i = 0; i < phrase.Length; i++)
        {
            // Unknown readings can pass through one character at a time.
            var previous = paths[i].Values.MinBy(p => p.Cost)!;
            paths[i+1][0] = new(previous.Cost + 12000, ~i, false, previous);
            for (int length = 1; length <= Math.Min(MaxWord, phrase.Length - i); length++)
            {
                var (p, end) = Lookup(phrase.Slice(i, length));
                var dest = paths[i + length];
                while (p < end)
                {
                    int left = ShortAt(p), right = ShortAt(p + 2), cost = ShortAt(p + 4);
                    int best = dest.TryGetValue(right, out var old) ? old.Cost : int.MaxValue;
                    PathNode? parent = null;
                    foreach (var (pos, node) in paths[i])
                    {
                        int score = node.Cost + Link(pos, left & 0x7fff) + cost;
                        if (score < best) { best = score; parent = node; }
                    }
                    if (parent != null) dest[right] = new(best, p + 6, left >= 0x8000, parent);
                    p += 7 + data[p + 6] * 2;
                }
            }
        }
        var path = new Stack<PathNode>();
        var last = paths[^1].MinBy(kv => kv.Value.Cost + Link(kv.Key, 0)).Value;
        for (var node = last; node.Previous != null; node = node.Previous) path.Push(node);
        foreach (var node in path)
        {
            int p = node.Offset, start = result.Length;
            if (p < 0) result.Append(phrase[~p]);
            else result.Append(MemoryMarshal.Cast<byte, char>(data.AsSpan(p + 1, data[p] * 2)));
            words.Add(new(start, result.Length, node.Suffix));
        }
    }

    public (string Text, List<Word> Words) Restore(string text)
    {
        var result = new StringBuilder();
        var words = new List<Word>();
        for (int i = 0; i < text.Length;)
        {
            if (!Kana(text[i])) { result.Append(text[i++]); continue; }
            int start = i;
            while (i < text.Length && Kana(text[i])) i++;
            Decode(text.AsSpan(start, i - start), result, words);
        }
        return (result.ToString(), words);
    }
}
