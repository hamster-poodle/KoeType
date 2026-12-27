using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace KoeType;

internal static class SpokenNumbers
{
    static readonly string[] Pairs = ["（）", "「」", "『』", "【】"];
    static readonly Regex Numeric = new(@"^(?:[0-9]+|[0-9]{1,3}(?:,[0-9]{3})+)(?:\.[0-9]+)?$");
    static readonly Regex Date = new(@"^(?:(?:([0-9]{4})年)?([0-9]{1,2})月([0-9]{1,2})日|(?:([0-9]{4})/)?([0-9]{1,2})/([0-9]{1,2}))$");

    // One dictation fragment, one reversible choice. Keep the actual transcription first.
    internal static string[]? Choices(string text)
    {
        string value = text.EndsWith('。') ? text[..^1] : text;
        var date = Date.Match(value);
        if (date.Success)
        {
            var g = date.Groups;
            if (g[2].Success) return [text, (g[1].Success ? $"{g[1]}/" : "") + $"{g[2]}/{g[3]}"];
            return [text, (g[4].Success ? $"{g[4]}年" : "") + $"{g[5]}月{g[6]}日"];
        }
        int pair = value.Length < 2 ? -1 : Array.FindIndex(Pairs, p => p[0] == value[0] && p[1] == value[^1]);
        if (pair >= 0) value = value[1..^1];
        if (!Numeric.IsMatch(value)) return null;
        List<string> forms = [text];
        if (pair < 0)
        {
            int point = value.IndexOf('.');
            int length = point < 0 ? value.Length : point;
            if (value.Contains(',')) forms.Add(value.Replace(",", ""));
            else if (length > 3 && value[0] != '0')
            {
                var grouped = new StringBuilder();
                for (int i = 0; i < value.Length; i++)
                {
                    if (i > 0 && i < length && (length - i) % 3 == 0) grouped.Append(',');
                    grouped.Append(value[i]);
                }
                forms.Add(grouped.ToString());
            }
        }
        for (int n = 1; n <= Pairs.Length; n++)
        {
            int i = (pair + n) % Pairs.Length;
            forms.Add(i == pair ? value : Pairs[i][0] + value + Pairs[i][1]);
        }
        return forms.ToArray();
    }

    const string Key = @"(?:かぎ|カギ|鍵|鉤)";
    const string Cue = $@"(?:(?<double>(?:二重|にじゅう){Key}?)|(?<key>{Key})|(?<black>すみ(?:つき)?|墨付き?|隅|くろ|黒)|丸|まる|マル)?(?:かっこ|カッコ|括弧)";
    const string Digit = @"[0-9０-９〇零一二三四五六七八九]";
    static readonly string[] Readings = ["ぜろ", "いち", "に", "さん", "よん", "ご", "ろく", "なな", "はち", "きゅう"];
    static readonly string SpokenDigit = $"(?:{Digit}|ゼロ|{string.Join('|', Readings)})";
    static readonly string Number = $@"(?:{Digit}{{1,3}}(?:[,，]{Digit}{{3}})+(?:[.．]{Digit}+)?|{Digit}+(?:[/／]{Digit}+)+|" +
        $@"{SpokenDigit}(?:てん|点){SpokenDigit}+(?=。?$|です)|" +
        $@"[0-9０-９〇零一二三四五六七八九十百千]+(?:[.．点]{Digit}+)?)";
    const string Close = @"(?:かっこ|カッコ|括弧)?(?:閉じ|とじ|トジ|と字)(?:かっこ|カッコ|括弧)?";
    static readonly Regex Command = new(
        $@"(?<!角|閉じ|とじ){Cue}(?:開け|あけ)?[ 、　]*(?<number>(?>{Number}))" +
        $@"(?![.．,，/／:]{Digit})(?:[ 、　]*{Close}|(?=$|[ 　、，。,.！？!?ぁ-ん点]))");
    const string Japanese = @"[ぁ-んァ-ヶ一-龠々ー、 ]*";
    static readonly Regex PossibleOmission = new(
        $@"^(?:(?<number>{Number})(?<close>と字|とじ|閉じ)?|(?<before>{Japanese})(?<number>[0-9]+\.[0-9]+)(?<after>{Japanese}))。?$");
    static readonly Regex Separator = new(
        @"(?<=[0-9０-９])[ 、　]*(?<name>カンマ|コンマ|かんま|こんま|スラッシュ|すらっしゅ|ドット|どっと)[ 、　]*(?=[0-9０-９])");
    static readonly Regex MisheardComma = new(@"^([0-9]{1,3})[ 、　]*緩和[ 、　]*([0-9]{3})。?$");
    static readonly Regex Fragment = new(@"^[0-9０-９]+(?:[.,/][0-9０-９]+)+。?$");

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
        var cue = Command.Match(alternate);
        if (!cue.Success) return text;
        string expected = before + Wrap(cue, number) + after;
        if (Format(alternate).TrimEnd('。') != expected) return text;
        return before.Length + after.Length > 0 && text.EndsWith('。') ? expected + "。" : expected;
    }

    internal static string Format(string text)
    {
        // Limit the カンマ/緩和 homophone to an isolated thousands group.
        var comma = MisheardComma.Match(text);
        if (comma.Success) return $"{comma.Groups[1]},{comma.Groups[2]}";
        string joined = Separator.Replace(text, m => m.Groups["name"].Value switch
        {
            "スラッシュ" or "すらっしゅ" => "/",
            "ドット" or "どっと" => ".",
            _ => ","
        });
        if (joined != text && Fragment.IsMatch(joined))
            return joined.TrimEnd('。').Normalize(NormalizationForm.FormKC);
        text = joined;
        // A lone command is an insertion fragment. Preserve sentence punctuation in prose.
        var first = Command.Match(text);
        if (!first.Success) return text;
        if (first.Index == 0 && first.Length == text.Length - 1 && text[^1] == '。') text = text[..^1];
        return Command.Replace(text, m => Wrap(m, Digits(m.Groups["number"].Value)));
    }

    static string Wrap(Match cue, string value)
    {
        string pair = Pairs[cue.Groups["key"].Success ? 1 : cue.Groups["double"].Success ? 2 :
            cue.Groups["black"].Success ? 3 : 0];
        return pair[0] + value + pair[1];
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
