#if WINDOWS
using System.Runtime.InteropServices;

namespace Hamster.Spelling;

public readonly record struct Morph(string Reading, string Value, bool StartsPhrase = true, ushort Pos = 0)
{
    public bool IsNoun => Pos is >= 100 and <= 128;
    // General nouns, verbs and adjectives. Leave proper names, numbers and
    // function words to the original analysis or an explicit correction.
    public bool Common => Pos is >= 100 and <= 105 or >= 200 and <= 239 or >= 300 and <= 305;
}

// Windows SDK msime.h. Open, use and close IFELanguage on the same worker thread.
public sealed class WindowsJapanese : IDisposable
{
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

    public List<Morph> Convert(string kana) => Analyze(kana, false);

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
                words.Add(new(reverse ? output : input, reverse ? input : output, i == 0 || (w.Flags & 1) != 0, w.Pos));
                read += w.ReadLength;
                written += w.DisplayLength;
            }
            if (read != text.Length || written != value.Length) return false;
            destination.AddRange(words);
            return true;
        }
        finally { Marshal.FreeCoTaskMem(memory); }
    }
}
#endif
