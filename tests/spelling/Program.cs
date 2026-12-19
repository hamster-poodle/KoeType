using Hamster.Spelling;

using var model = new SpellingModel(args[0]);
var file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
try
{
    var dictionary = new CorrectionDictionary(file);
    foreach (string[] group in new string[][] {
        ["橋", "箸", "端"], ["吸収", "給仕様", "旧仕様", "九州"], ["使用", "仕様"], ["a", "à"]
    })
        if (!dictionary.TrySaveGroup(null, group)) throw new Exception("Dictionary setup failed");

    void Check(string input, string? expected = null)
    {
        var matches = dictionary.FindMatches(input);
        var choices = model.Choose(input, matches);
        if (matches.Count == 0 || matches.Count != choices?.Length ||
                matches.Where((m, i) => choices[i].Length != 1 && choices[i].Length != m.Candidates.Count ||
                    choices[i].Distinct().Count() != choices[i].Length ||
                    choices[i].Any(j => (uint)j >= (uint)m.Candidates.Count)).Any())
                throw new Exception($"Incomplete decision for {input}");
            string output = CorrectionDictionary.Compose(input, matches, choices.Select(c => c[0]).ToArray());
        if (expected != null && output != expected) throw new Exception($"Unexpected decision for {input}: {output}");
    }
    Check("川の上の橋を渡り、店で橋を使ってそばを食べた。", "川の上の橋を渡り、店で箸を使ってそばを食べた。");
    Check("このスポンジは大量の水を旧仕様します。", "このスポンジは大量の水を吸収します。");
    Check("このライブラリの使用を確認してから、実際の開発で使用します。", "このライブラリの仕様を確認してから、実際の開発で使用します。");
    Check("使用書", "仕様書");
    Check("仕様です。");
    Check("橋");
    Check("その橋を見てください。");
    Check("吸収で買ったタオルは、水をよく吸収します。");
    Check("We took our winter coats to the shop.", "We took our winter coats to the shop.");
    string Recover(string raw, SpellingIndex index)
    {
        var plan = model.RestoreKana(raw, index);
        if (plan == null) return raw;
        return CorrectionDictionary.Compose(plan.Text, plan.Slots, plan.Ranks.Select(r => r[0]).ToArray());
    }
    const string reading = "このさきのはしのぶぶんにははしがかかってそのさきにはしやさんがうってます。";
    if (dictionary.FindMatches(reading).Count != 0 ||
        Recover(reading, dictionary.Index) != "この先の端の部分には橋がかかってその先に箸屋さんが売ってます。")
        throw new Exception("Three homophones in one kana-only utterance");
    if (Recover("わたしはしごとをしています。", dictionary.Index) != "私は仕事をしています。" ||
        Recover("はしのうえではしをつかってごはんをたべました。", dictionary.Index) != "橋の上で箸を使ってご飯を食べました。")
        throw new Exception("Kana matches must respect word boundaries and context");
    if (Recover("あしたのかいぎのしりょうを、じゅんびしてください。", new SpellingIndex([])) !=
        "明日の会議の資料を、準備してください。")
        throw new Exception("Kana restoration with no personal dictionary must preserve punctuation");
    foreach (string normal in new[] { "おはようございます。", "はし", "明日のかいぎのしりょうをじゅんびしてください。",
                                      "Hello, これからよろしくおねがいします。", "회의 자료를 준비해 주세요.", new string('あ', 513) })
        if (model.RestoreKana(normal, dictionary.Index) != null)
            throw new Exception($"Short, mixed or oversized input should pass through: {normal}");
    Console.WriteLine("PASS: kana-only recovery, three homophones, word boundaries, punctuation and untouched mixed input");
    if (!dictionary.TrySaveGroup(0, ["橋", "箸"])) throw new Exception("Dictionary edit failed");
    Check("新製品の使用書をよく読んでから使用してください。あとは橋と箸です。");
    Check("製品の使用書を読んでから使用してください。橋を渡った先のお店で橋を使ってうどんを食べた。",
          "製品の仕様書を読んでから使用してください。橋を渡った先のお店で箸を使ってうどんを食べた。");
    Check("data: 使用書を読んでください。", "data: 仕様書を読んでください。");
    Check(string.Concat(Enumerable.Repeat("橋を渡る。", 26)));
    foreach (var raw in new[] { "登録した言葉を含まない文章です。", new string('水', 2100) + "旧仕様" })
    {
        var matches = dictionary.FindMatches(raw);
        if (model.Choose(raw, matches) != null)
            throw new Exception("Missing output must preserve recognition");
    }
    const string automatic = "じゃあこの使用書を読んで使用した結果のあなたの箸の使い方を橋を渡ったところをね示して。";
    if (model.Choose(automatic, dictionary.FindMatches(automatic)) is not [[1], [0], [1], [0]])
        throw new Exception("Clear choices should not ask for confirmation.");
    if (!dictionary.TryAddEquivalent("仕様", "試用")) throw new Exception("Three-way group");
    // Quantized scores can put a different word first on arm64 and x64.
    const string close = "新しい仕様についてお話しします。";
    var closeSlots = dictionary.FindMatches(close);
    var ranked = model.Choose(close, closeSlots);
    if (ranked is not [{ Length: 3 }] || !ranked[0].Order().SequenceEqual([0,1,2]))
        throw new Exception("Close words should offer the entire registered group.");
    Console.WriteLine("PASS: ranked close calls, direct decisions, short text, mixed lengths, word boundaries, no match, length limit");

    void Name(string[] group, string text, string expected)
    {
        var slots = new SpellingIndex([group]).FindMatches(text);
        var ranks = model.Choose(text, slots);
        if (ranks == null || ranks.Any(r => r.Length != 1) ||
            CorrectionDictionary.Compose(text, slots, ranks.Select(r => r[0]).ToArray()) != expected)
            throw new Exception($"Expected automatic {expected} for {text}, got {System.Text.Json.JsonSerializer.Serialize(ranks)}");
    }
    string[] names = ["コーデックス", "Codex"];
    Name(names, "コーデックスすごい。", "Codexすごい。");
    Name(["Codex", "コーデックス"], "コーデックスすごい。", "Codexすごい。");
    Name(["codex", "コーデックス"], "コーデックスすごい。", "codexすごい。");
    Name(names, "コーデックスでコードを書いています。", "Codexでコードを書いています。");
    Name(names, "コーデックスというカタカナ語です。", "コーデックスというカタカナ語です。");
    Name(names, "中世のコーデックスを図書館で調べた。", "中世のコーデックスを図書館で調べた。");
    Name(names, "I use Codex to write code.", "I use Codex to write code.");
    Name(names, "PreCodexとCodexes", "PreCodexとCodexes");
    Name(["アップル", "Apple"], "アップルパイとアップルジュース", "アップルパイとアップルジュース");
    Name(["マック", "Mac"], "ビッグマックを食べた。", "ビッグマックを食べた。");
    Name(["マック", "Mac"], "マックで開発して、マックでポテトを食べた。", "Macで開発して、マックでポテトを食べた。");
    Name(["スイッチ", "Switch"], "スイッチでゲームをやる。", "Switchでゲームをやる。");
    Name(["スイッチ", "Switch"], "電気のスイッチを押した。", "電気のスイッチを押した。");
    Console.WriteLine("PASS: registered names, case, kana references, compound boundaries and independent contexts");

    var root = Directory.CreateTempSubdirectory("Spelling-");
    try
    {
        var profile = CorrectionDictionary.ForProfile(root.FullName);
        string Dictate(string text)
        {
            profile.Refresh();
            var slots = profile.FindMatches(text);
            if (slots.Count == 0) return text;
            var choices = model.Choose(text, slots) ?? throw new Exception("No ranking");
            return CorrectionDictionary.Compose(text, slots, choices.Select(rank => rank.Single()).ToArray());
        }
        if (Dictate("コーデックス") != "codex" || Dictate("コーデックスすごい。") != "codexすごい。" ||
            Dictate("コーデックスというカタカナ語です。") != "コーデックスというカタカナ語です。")
            throw new Exception("First-use name entry");
        string typed = Path.Combine(root.CreateSubdirectory("HamType").FullName, "words.json");
        string voice = Path.Combine(root.CreateSubdirectory("KoeType").FullName, "dictionary.json");
        const string oldTyped = """[{"Reading":"はむたいぷ","Forms":["HamType"]},{"Reading":"はし","Forms":["橋","箸"]}]""";
        const string oldVoice = """{"groups":[["コーデックス","Codex"],["箸","端"]]}""";
        File.WriteAllText(voice, """{"groups":[["使用","仕様"],["橋","端","箸"]]}""");
        profile.Refresh();
        if (profile.Index.Candidates("しよう", "しよう") is not ["仕様", "使用"] ||
            profile.Index.Candidates("はし", "橋") is not ["橋", "箸", "端"])
            throw new Exception("An existing voice group hid the IME reading or Space candidate");
        File.WriteAllText(typed, oldTyped);
        File.WriteAllText(voice, oldVoice);
        profile = CorrectionDictionary.ForProfile(root.FullName);
        var other = CorrectionDictionary.ForProfile(root.FullName);
        if (Dictate("コーデックスすごい。") != "Codexすごい。" ||
            Dictate("ハムタイプを使う。") != "HamTypeを使う。" ||
            Dictate("ハムタイプライター") != "ハムタイプライター" ||
            profile.Index.Candidates("はし", "橋")?.Length != 3)
            throw new Exception("Legacy import, casing and fixed reading");
        string shared = Path.Combine(root.FullName, "Hamster", "Spelling.json");
        if (!profile.TryLearn([new("はし", "橋", "端"), new("はむたいぷ", "HamType", "ハムタイプ")]) ||
            File.Exists(shared)) throw new Exception("Unchanged and fixed groups must not trigger migration");
        if (!profile.TryLearn([new("しんど", "震度", "深度")]) ||
            !File.Exists(shared) || Dictate("震度モデルと地震の震度です。") != "深度モデルと地震の震度です。" ||
            Dictate("ハムタイプを使う。") != "HamTypeを使う。")
            throw new Exception("First confirmed correction did not import existing dictionaries");
        other.Refresh();
        int name = profile.Groups.ToList().FindIndex(g => g.Contains("Codex"));
        var first = profile.Groups[name];
        if (!other.TryRemoveGroup(name) || !profile.TryAddEquivalent("マック", "Mac") ||
            profile.TryRemoveGroup(name, first) || Dictate("コーデックスすごい。") != "コーデックスすごい。" ||
            File.ReadAllText(typed) != oldTyped || File.ReadAllText(voice) != oldVoice)
            throw new Exception("Old dictionary overwrote a newer edit");
        other.Refresh();
        if (other.Index.Candidates("まっく", "マック")?.Contains("Mac") != true ||
            other.Index.Candidates("はし", "橋")?.Length != 3)
            throw new Exception("Partial save");
        if (!other.TryAddEquivalent("進度", "新戸") ||
            !profile.TryLearn([new("しんど", "震度", "進度"), new("まっく", "マック", "Mac")]) ||
            profile.Entries.Single(g => g.Readings.Contains("しんど")).Forms is not ["震度", "深度", "進度", "新戸"] ||
            profile.Entries.Single(g => g.Readings.Contains("まっく")).Forms is not ["マック", "Mac"])
            throw new Exception("Stale learner failed to join the latest voice groups or attach the reading");
        var stamp = File.GetLastWriteTimeUtc(shared);
        if (!profile.TryLearn([new("しんど", "進度", "深度")]) || File.GetLastWriteTimeUtc(shared) != stamp)
            throw new Exception("Duplicate learning rewrote the dictionary");
        var writers = Enumerable.Range(0, 4).Select(_ => CorrectionDictionary.ForProfile(root.FullName)).ToArray();
        Parallel.For(0, writers.Length, i =>
        {
            if (!writers[i].TryLearn([new("こうせい", "構成", new[] { "公正", "校正", "更生", "厚生" }[i])]))
                throw new Exception("Concurrent learning lost the writer lock");
        });
        other.Refresh();
        if (other.Entries.Single(g => g.Readings.Contains("こうせい")).Forms.Length != 5)
            throw new Exception("Simultaneous corrections overwrote one another");
        File.WriteAllText(shared, "{");
        if (profile.TryLearn([new("あめ", "雨", "飴")]) || File.ReadAllText(shared) != "{")
            throw new Exception("A correction replaced a broken dictionary");
        Console.WriteLine("PASS: automatic first save, aliases, fixed forms, duplicate, competing writers and unreadable file");
        Console.WriteLine("PASS: profile import, shared defaults, casing, simultaneous readers, stale edits and fixed aliases");
    }
    finally { root.Delete(true); }
}
finally { File.Delete(file); }
