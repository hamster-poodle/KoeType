using KoeType.Desktop;
using KoeType.Spelling;

using var model = new SpellingModel(args[0]);
var file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
try
{
    var dictionary = new CorrectionDictionary(file);
    foreach (string[] group in new string[][] {
        ["橋", "箸", "端"], ["吸収", "給仕様", "旧仕様", "九州"], ["使用", "仕様"], ["a", "à"]
    })
        if (!dictionary.TrySaveGroup(null, group)) throw new Exception("Dictionary setup failed");

    void Check(string input, string? expected)
    {
        var matches = dictionary.FindMatches(input);
        var slots = matches.Select(m => new Slot(m.Start, m.Source, m.Candidates)).ToArray();
        int[]? choices = model.Choose(input, slots);
        string? output = choices == null ? null : CorrectionDictionary.Compose(input, matches, choices);
        if (output != expected) throw new Exception($"Unexpected decision for {input}: {output ?? "manual"}");
    }
    Check("川の上の橋を渡り、店で橋を使ってそばを食べた。", "川の上の橋を渡り、店で箸を使ってそばを食べた。");
    Check("このスポンジは大量の水を旧仕様します。", "このスポンジは大量の水を吸収します。");
    Check("このライブラリの使用を確認してから、実際の開発で使用します。", "このライブラリの仕様を確認してから、実際の開発で使用します。");
    Check("仕様です。", null);
    Check("その橋を見てください。", null);
    Check("吸収で買ったタオルは、水をよく吸収します。", null);
    Check("We took our winter coats to the shop.", null);
    Check("登録した言葉を含まない文章です。", null);
    Check(new string('水', 2100) + "旧仕様", null);
    Console.WriteLine("PASS: contextual choices, mixed lengths, short/ambiguous text, substring, no match, length limit");
}
finally { File.Delete(file); }
