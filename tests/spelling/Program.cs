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
        var choices = model.Choose(input, slots);
        string? output = null;
        if (choices != null)
        {
            var (text, pending) = CorrectionDictionary.ApplyDecisions(input, matches, choices);
            if (pending.Count == 0) output = text;
        }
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
    // The first two occurrences are clear, the last two are ambiguous. Only those two need a choice.
    if (!dictionary.TrySaveGroup(0, ["橋", "箸"])) throw new Exception("Dictionary edit failed");
    const string mixed = "新製品の使用書をよく読んでから使用してください。あとは橋と箸です。";
    var found = dictionary.FindMatches(mixed);
    var decisions = model.Choose(mixed, found.Select(m => new Slot(m.Start, m.Source, m.Candidates)).ToArray());
    if (decisions is not [1, 0, null, null]) throw new Exception("Expected two decisions and two unresolved words");
    var (preview, review) = CorrectionDictionary.ApplyDecisions(mixed, found, decisions);
    if (preview != "新製品の仕様書をよく読んでから使用してください。あとは橋と箸です。" ||
        review is not [{ Source: "橋" }, { Source: "箸" }] ||
        CorrectionDictionary.Compose(preview, review, [1, 1]) != "新製品の仕様書をよく読んでから使用してください。あとは箸と橋です。")
        throw new Exception("Manual choices overwrote an automatic decision");
    Console.WriteLine("PASS: contextual choices, partial review, mixed lengths, short/ambiguous text, substring, no match, length limit");
}
finally { File.Delete(file); }
