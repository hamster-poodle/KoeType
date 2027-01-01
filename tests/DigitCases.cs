namespace Hamster.Spelling;

// Run the same first-word selection and correction through both Windows hosts.
internal static class DigitCases
{
    public static readonly (string Keys, string Text, string Reading)[] Sentences =
    [
        ("3karahajimaru", "3から始まる", "さん"),
        ("3kai", "3回", "さん"),
        ("3woerabu", "3を選ぶ", "さん"),
        ("0kai", "0回", "ぜろ"),
        ("7kai", "7回", "なな")
    ];
}
