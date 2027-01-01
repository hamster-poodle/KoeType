#if WINDOWS
using System.Runtime.InteropServices;

namespace Hamster.Spelling;

public readonly record struct Morph(string Reading, string Value, bool StartsPhrase = true, ushort Pos = 0)
{
    // Keep the nouns individually editable, but don't rescore an isolated
    // character from an already recognized expression (才 → 際 or 彩).
    public bool InExpression { get; init; }
    public bool IsNoun => Pos is >= 100 and <= 128;
    // General nouns, verbs and adjectives. Leave proper names, numbers and
    // function words to the original analysis or an explicit correction.
    public bool Common => !InExpression && Pos is >= 100 and <= 105 or >= 200 and <= 239 or >= 300 and <= 305;
}

// Windows SDK msime.h. Open, use and close IFELanguage on the same worker thread.
public sealed class WindowsJapanese : IDisposable
{
    // Alternative input for the complete expression, never a general
    // substitution of ぶ for ぷ or of 天賦 for the name 天武.
    const string TalentReading = "てんぷのさい";
    const string TalentAlias = "てんぶのさい";

    internal static bool PhoneticExpression(string text) =>
        (text.Contains(TalentReading, StringComparison.Ordinal) || text.Contains(TalentAlias, StringComparison.Ordinal)) &&
        JapaneseKana.Applies(text, TalentReading.Length);

    public static bool CanLearn(string reading, string before, string after) =>
        before != after &&
        !(reading == "かくにん" && after == "角煮") &&
        !(reading == "たんに" && (before == "単位" || after == "単位")) &&
        !(reading is "てんぶ" or "てんむ" && (before == "天賦" || after == "天賦"));

    // Manual selection only. A digit may be read by itself or as part of a joined word.
    public static string? DigitReading(char c) => (c >= '０' ? c - '０' : c - '0') switch
    {
        0 => "ぜろ", 1 => "いち", 2 => "に", 3 => "さん", 4 => "よん",
        5 => "ご", 6 => "ろく", 7 => "なな", 8 => "はち", 9 => "きゅう",
        _ => null
    };

    public static bool IsolatedDigit(string text, int at)
    {
        static bool PartOfNumber(char c) => char.IsDigit(c) || char.IsAsciiLetter(c) ||
            c is >= 'Ａ' and <= 'Ｚ' or >= 'ａ' and <= 'ｚ';
        static bool Separator(char c) => c is '.' or ',' or '/' or ':' or '-' or '．' or '，' or '／' or '：' or '－'
            or 'ー' or '・' or '点' or '万' or '千' or '百' or '億' or '兆' or '時' or '分';
        if ((uint)at >= text.Length || DigitReading(text[at]) == null) return false;
        if (at > 0 && PartOfNumber(text[at - 1]) || at + 1 < text.Length && PartOfNumber(text[at + 1]))
            return false;
        // A final path segment, query value or fragment can be a single digit.
        int begin = at;
        while (begin > 0 && text[begin - 1] is >= '!' and <= '~') begin--;
        var prefix = text.AsSpan(begin, at - begin);
        if (prefix.Contains('/') || prefix.Contains('.') && prefix.ContainsAny('?', '#')) return false;
        // Protect both sides of dates such as 2月3日 and the IME's 2がつ3にち.
        foreach (string unit in new[] { "年", "月", "日", "ねん", "がつ", "にち", "てん", "じ", "ふん", "ぷん" })
        {
            int next = at + unit.Length + 1, previous = at - unit.Length - 1;
            if (next < text.Length && char.IsDigit(text[next]) && text.AsSpan(at + 1, unit.Length).SequenceEqual(unit) ||
                previous >= 0 && char.IsDigit(text[previous]) && text.AsSpan(previous + 1, unit.Length).SequenceEqual(unit))
                return false;
        }
        if (at > 1 && char.IsDigit(text[at - 2]) && (Separator(text[at - 1]) || text[at - 1] == '、')) return false;
        if (at + 2 >= text.Length || !char.IsDigit(text[at + 2])) return true;
        if (text[at + 1] != '、') return !Separator(text[at + 1]);
        // Keep number lists intact, but allow a new date after a pause (3、12月3日).
        var unitAfterPause = text.AsSpan(at + 2).TrimStart("0123456789０１２３４５６７８９");
        return unitAfterPause is ['年' or '月' or '日', ..] || unitAfterPause.StartsWith("がつ") ||
            unitAfterPause.StartsWith("ねん") || unitAfterPause.StartsWith("にち");
    }

    [ComImport, Guid("019F7152-E6DB-11D0-83C3-00C04FDDB82E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IFELanguage
    {
        void Open();
        void Close();
        [PreserveSig] int GetJMorphResult(uint request, uint mode, int length,
            [MarshalAs(UnmanagedType.LPWStr)] string text, IntPtr info, out IntPtr result);
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    struct Result
    {
        public uint Size;
        public IntPtr Output;
        public ushort Length;
        public IntPtr Reading;
        public ushort ReadingLength;
        public IntPtr InputPos, OutputIndex, ReadingIndex, MonoRuby, Words;
        public int Count;
        public IntPtr Private;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    struct Word
    {
        public ushort DisplayStart, ReadStart, DisplayLength, ReadLength;
        public uint Reserved;
        public ushort Pos, Flags;
        public IntPtr Info;
    }

    readonly IFELanguage language;

    public WindowsJapanese()
    {
        language = (IFELanguage)Activator.CreateInstance(Type.GetTypeFromProgID("MSIME.Japan", true)!)!;
        language.Open();
    }

    public void Dispose()
    {
        try { language.Close(); }
        finally { Marshal.FinalReleaseComObject(language); }
    }

    public List<Morph> Convert(string kana)
    {
        var words = Analyze(kana, false);
        if (!kana.Contains(TalentAlias, StringComparison.Ordinal)) return words;

        // A raw replacement could split 回転部 or 才能. Require a complete
        // noun first, then let Windows parse the rest of the sentence with
        // the standard reading. Keep the original keys for user entries.
        char[]? alternate = null;
        int at = 0;
        foreach (var word in words)
        {
            if (word.Reading == "てんぶ" && kana.AsSpan(at).StartsWith(TalentAlias, StringComparison.Ordinal))
            {
                alternate ??= kana.ToCharArray();
                alternate[at + 2] = TalentReading[2];
            }
            at += word.Reading.Length;
        }
        if (alternate == null) return words;

        var parsed = Analyze(new string(alternate), false);
        at = 0;
        for (int i = 0; i < parsed.Count; i++)
        {
            var word = parsed[i];
            var original = kana.AsSpan(at, word.Reading.Length);
            at += word.Reading.Length;
            if (original.SequenceEqual(word.Reading)) continue;
            if (!original.SequenceEqual("てんぶ") || word is not { Reading: "てんぷ", InExpression: true }) return words;
            parsed[i] = word with { Reading = "てんぶ" };
        }
        return parsed;
    }

    // Reverse the transcription for readings and word boundaries only. Keep
    // the actual input, including its spaces, punctuation and Latin casing.
    internal List<Morph> Readings(string text) => Analyze(text, true);

    List<Morph> Analyze(string text, bool reverse)
    {
        var tokens = new List<Morph>();
        int begin = 0;
        while (begin < text.Length)
        {
            if (!JapaneseChar(text[begin]))
            {
                string literal = text[begin++].ToString();
                tokens.Add(new(literal, literal));
                continue;
            }
            int end = begin + 1;
            while (end < text.Length && end - begin < 72 && JapaneseChar(text[end])) end++;
            string part = text[begin..end];
            // A single dictated kanji (橋。) still needs its reading for Space.
            if ((!reverse && part.Length == 1) || !TryPhrase(part, reverse, tokens))
                tokens.Add(new(part, part));
            begin = end;
        }
        return tokens;

        bool JapaneseChar(char c) => c is >= 'ぁ' and <= 'ゖ' or 'ー' or 'ヵ' or 'ヶ' ||
            (reverse ? c is >= 'ァ' and <= 'ヺ' or >= '一' and <= '鿿' or '々' : c == '、');
    }

    bool TryPhrase(string text, bool reverse, List<Morph> destination)
    {
        const uint convert = 0x10000, phonetic = 0x30000, multipleClauses = 0x02000000, bestFirst = 0x4000;
        int hr = language.GetJMorphResult(reverse ? phonetic : convert, multipleClauses | bestFirst,
            text.Length, text, IntPtr.Zero, out var memory);
        if (memory == IntPtr.Zero) return false;
        try
        {
            if (hr != 0) return false;
            var result = Marshal.PtrToStructure<Result>(memory);
            if (result.Length == 0 || result.Output == 0 || result.Words == 0 ||
                result.Count <= 0 || result.Count > text.Length) return false;
            string value = Marshal.PtrToStringUni(result.Output, result.Length);
            List<Morph> words = new(result.Count);
            int read = 0, written = 0;
            for (int i = 0; i < result.Count; i++)
            {
                var w = Marshal.PtrToStructure<Word>(result.Words + i * Marshal.SizeOf<Word>());
                if (w.ReadStart != read || w.DisplayStart != written || w.ReadLength == 0 ||
                    read + w.ReadLength > text.Length || written + w.DisplayLength > value.Length) return false;
                // WDD.fPhrase joins inflections (青 + い). Nouns (msime.h,
                // JPOS_MEISHI_FUTSU .. JPOS_KAZU_SUSHI) can be looked up alone,
                // leaving honorifics and particles such as さんと untouched.
                string input = text.Substring(read, w.ReadLength), output = value.Substring(written, w.DisplayLength);
                var word = new Morph(reverse ? output : input, reverse ? input : output,
                    i == 0 || (w.Flags & 1) != 0, w.Pos);
                // IFELanguage can mark even a nominal suffix (JPOS_SETSUBI)
                // as a new phrase: 社会 + 人, 転 + 部. Look up the whole noun
                // in both directions before applying shorter personal readings.
                if (word.Pos == 800 && word.Value is [>= '一' and <= '鿿'] &&
                    words.Count > 0 && words[^1] is { IsNoun: true } noun)
                    words[^1] = noun with { Reading = noun.Reading + word.Reading, Value = noun.Value + word.Value };
                else words.Add(word);
                read += w.ReadLength;
                written += w.DisplayLength;
            }
            if (read != text.Length || written != value.Length) return false;
            for (int i = 2; i < words.Count; i++)
            {
                if (words[i - 1].Value != "の" || words[i].Value != "才" ||
                    !(words[i - 2].Value == "天賦" || reverse && words[i - 2].Value == "天武")) continue;
                words[i - 2] = words[i - 2] with { InExpression = true };
                words[i] = words[i] with { InExpression = true };
            }
            destination.AddRange(words);
            return true;
        }
        finally { Marshal.FreeCoTaskMem(memory); }
    }
}
#endif
