using System;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace KoeType;

internal static class SpokenParentheses
{
    const string Cue = @"(?:丸|まる|マル)?(?:かっこ|カッコ|括弧)";
    const string Digit = @"[0-9０-９〇零一二三四五六七八九]";
    static readonly string[] Readings = ["ぜろ", "いち", "に", "さん", "よん", "ご", "ろく", "なな", "はち", "きゅう"];
    static readonly string SpokenDigit = $"(?:{Digit}|ゼロ|{string.Join('|', Readings)})";
    static readonly string Number = $@"(?:{SpokenDigit}(?:てん|点){SpokenDigit}+(?=。?$|です)|" +
        $@"[0-9０-９〇零一二三四五六七八九十百千]+(?:[.．点]{Digit}+)?)";
    const string Close = $@"(?:{Cue})?(?:閉じ|とじ|トジ|と字)(?:{Cue})?";
    static readonly Regex Command = new(
        $@"(?<!かぎ|カギ|鍵|二重|角|墨付き|墨付|閉じ|とじ){Cue}(?:開け|あけ)?[ 、　]*(?<number>(?>{Number}))" +
        $@"(?![.．,，/:]{Digit})(?:[ 、　]*{Close}|(?=$|[ 　、，。,.！？!?ぁ-ん点]))");
    const string Japanese = @"[ぁ-んァ-ヶ一-龠々ー、 ]*";
    static readonly Regex PossibleOmission = new(
        $@"^(?:(?<number>{Number})(?<close>と字|とじ|閉じ)?|(?<before>{Japanese})(?<number>[0-9]+\.[0-9]+)(?<after>{Japanese}))。?$");

    internal static string Resolve(string text, float[] samples, LocalRecognizer model, CancellationToken token)
    {
        string formatted = Format(text);
        if (formatted != text) return formatted;

        // Cohere can swallow 「かっこ」 before a number. Shift the audio within the
        // decoder window once, and accept only an explicit cue for the same number.
        var match = PossibleOmission.Match(text);
        if (!match.Success) return text;
        string before = match.Groups["before"].Value, after = match.Groups["after"].Value;
        string number = Digits(match.Groups["number"].Value);
        // Calibrated on short Japanese commands with and without trailing speech.
        int leadMs = before.Length == 0 && (after.Length > 0 || match.Groups["close"].Success) ? 500 : 950;
        int padding = leadMs * 16;
        if (samples.Length > 30 * 16000 - padding) return text;
        var shifted = new float[samples.Length + padding];
        samples.CopyTo(shifted, padding);
        string alternate;
        try { alternate = model.Transcribe(shifted, "ja", token); }
        catch (TranscribeException) { return text; }
        string expected = $"{before}（{number}）{after}";
        if (!Command.IsMatch(alternate) || Format(alternate).TrimEnd('。') != expected) return text;
        return before.Length + after.Length > 0 && text.EndsWith('。') ? expected + "。" : expected;
    }

    internal static string Format(string text)
    {
        // A lone command is an insertion fragment. Preserve sentence punctuation in prose.
        var first = Command.Match(text);
        if (!first.Success) return text;
        if (first.Index == 0 && first.Length == text.Length - 1 && text[^1] == '。') text = text[..^1];
        return Command.Replace(text, m => $"（{Digits(m.Groups["number"].Value)}）");
    }

    static string Digits(string raw)
    {
        string number = raw.Normalize(NormalizationForm.FormKC).Replace("てん", ".").Replace('点', '.')
            .Replace('零', '0').Replace("ゼロ", "0");
        for (int i = 0; i < 10; i++)
            number = number.Replace("〇一二三四五六七八九"[i], (char)('0' + i)).Replace(Readings[i], i.ToString());
        if (number.AsSpan().IndexOfAny('十', '百', '千') < 0) return number;

        int total = 0, previous = 10000, digit = 0;
        foreach (char c in number)
        {
            int unit = c switch { '千' => 1000, '百' => 100, '十' => 10, _ => 0 };
            if (unit > 0)
            {
                if (unit >= previous) return raw;
                total += Math.Max(1, digit) * unit;
                previous = unit;
                digit = 0;
            }
            else if (c == '.') break;
            else if (digit == 0 && c != '0') digit = c - '0';
            else return raw;
        }
        int point = number.IndexOf('.');
        return (total + digit).ToString() + (point < 0 ? "" : number[point..]);
    }
}
