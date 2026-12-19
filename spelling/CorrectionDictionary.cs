using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Hamster.Spelling;

// A transcription can supply spellings without a reading. Multiple readings
// can also refer to one group. Fixed expansions and literal keys stay distinct.
public sealed record WordGroup(string[] Forms, params string[] Readings)
{
    internal bool Alternatives => Forms.Length > 1 && !Readings.Any(r => char.IsAsciiLetter(r[0]));
}

public readonly record struct ManualCorrection(string Reading, string Before, string After);

public sealed class CorrectionDictionary
{
    static readonly string Profile = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    static string SharedPath(string root) => Path.Combine(root, "Hamster", "Spelling.json");
    public static string Local => SharedPath(Profile);
    static WordGroup[] TypingExamples =>
    [
        new(["要注意語"], "ようちゅういご"),
        new(["橋", "箸", "端"], "はし"),
        new(["仕様", "使用"], "しよう"),
        new(["github", "GitHub"], "github"),
        new(["GitHub"], "ぎっとはぶ")
    ];
    static WordGroup[] SharedExamples =>
    [
        new(["コーデックス", "codex"], "こーでっくす")
    ];
    public static WordGroup[] Examples => [..TypingExamples, ..SharedExamples];

    static readonly JsonSerializerOptions Json = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, WriteIndented = true
    };

    readonly string path;
    readonly string? profile;
    (DateTime Shared, DateTime Typed, DateTime Voice) modified;
    WordGroup[] entries = [];
    public bool Available { get; private set; }
    public IReadOnlyList<WordGroup> Entries => entries;
    public IReadOnlyList<IReadOnlyList<string>> Groups { get; private set; } = [];
    public SpellingIndex Index { get; private set; } = new([]);

    public CorrectionDictionary(string? path = null) : this(path ?? Local,
        path == null || string.Equals(path, Local, StringComparison.OrdinalIgnoreCase) ? Profile : null) { }

    public static CorrectionDictionary ForProfile(string root) => new(SharedPath(root), root);

    CorrectionDictionary(string path, string? profile)
    {
        this.path = Path.GetFullPath(path);
        this.profile = profile;
        Refresh();
    }

    public static bool IsDataError(Exception ex) => ex is IOException or UnauthorizedAccessException
        or JsonException or InvalidOperationException or InvalidDataException;

    string OldTyped => Path.Combine(profile!, "HamType", "words.json");
    string OldVoice => Path.Combine(profile!, "KoeType", "dictionary.json");

    (DateTime Shared, DateTime Typed, DateTime Voice) Stamp()
    {
        var stamp = File.GetLastWriteTimeUtc(path);
        if (profile == null || stamp != DateTime.FromFileTimeUtc(0)) return (stamp, default, default);
        return (stamp, File.GetLastWriteTimeUtc(OldTyped), File.GetLastWriteTimeUtc(OldVoice));
    }

    // Readers only exchange complete snapshots. A failed read leaves the last
    // usable conversion index in service, but never permits a destructive save.
    public void Refresh()
    {
        try
        {
            var stamp = Stamp();
            if (Available && modified == stamp) return;
            Use(Load(), stamp);
        }
        catch (Exception ex) when (IsDataError(ex)) { Available = false; }
    }

    void Use(WordGroup[] words, (DateTime Shared, DateTime Typed, DateTime Voice) stamp)
    {
        var index = SpellingIndex.FromWords(words);
        Groups = words.Where(g => g.Alternatives).Select(g => (IReadOnlyList<string>)g.Forms).ToArray();
        entries = words;
        Index = index;
        modified = stamp;
        Available = true;
    }

    static string? ReadFile(string file)
    {
        try
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    record LegacyWord(string Reading, string[] Forms);

    WordGroup[] Load()
    {
        if (ReadFile(path) is { } json) return Join(ReadGroups(json));
        if (profile == null) return [];

        // Until the first edit or confirmed correction, use both files in place.
        // A saved (even empty) shared dictionary is definitive thereafter.
        string? voice = ReadFile(OldVoice);
        string? typed = ReadFile(OldTyped);
        var words = new List<WordGroup>();
        if (typed != null)
        {
            var old = JsonSerializer.Deserialize<LegacyWord[]>(typed) ?? throw new JsonException();
            foreach (var row in old)
            {
                if (row?.Reading == null) throw new JsonException();
                words.Add(new(row.Forms, row.Reading.Trim()));
            }
        }
        if (voice != null) words.AddRange(ReadGroups(voice));
        var imported = Join(words).ToList();
        foreach (var example in typed == null ? Examples : SharedExamples)
        {
            string reading = example.Readings.Single();
            if (imported.Any(g => g.Readings.Contains(reading, StringComparer.OrdinalIgnoreCase))) continue;
            if (example.Alternatives)
            {
                var overlaps = imported.Where(g =>
                    g.Forms.Intersect(example.Forms, StringComparer.OrdinalIgnoreCase).Any()).Take(2).ToArray();
                if (overlaps.Length != 0)
                {
                    // KoeType registrations specify membership and case. Carry
                    // over HamType's reading and Space order for shared forms.
                    if (overlaps is [{ Alternatives: true, Readings.Length: 0 } existing])
                    {
                        var ordered = example.Forms.Intersect(existing.Forms).Union(existing.Forms).ToArray();
                        imported[imported.IndexOf(existing)] = new(ordered, reading);
                    }
                    continue;
                }
            }
            imported.Add(example);
        }
        return imported.ToArray();
    }

    static IEnumerable<WordGroup> ReadGroups(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new JsonException();
        if (root.TryGetProperty("groups", out var groups))
        {
            if (root.TryGetProperty("version", out var version))
            {
                if (!version.TryGetInt32(out int v) || v != 1) throw new JsonException();
                return groups.Deserialize<WordGroup[]>() ?? throw new JsonException();
            }
            // KoeType spelling groups, before readings were stored with them.
            var previous = groups.Deserialize<string[][]>() ?? throw new JsonException();
            return previous.Select(forms => new WordGroup(forms));
        }
        var pairs = new List<WordGroup>();
        foreach (var pair in root.EnumerateObject())
            pairs.Add(new([pair.Name, pair.Value.GetString() ?? throw new JsonException()]));
        return pairs;
    }

    public static string[] CleanTerms(IEnumerable<string> fields) =>
        fields.Select(t => t.Trim()).Where(t => t.Length > 0).Distinct(StringComparer.Ordinal).ToArray();

    public static bool FitsIme(string[] forms) => forms.Length is >= 1 and <= 32 &&
        forms.All(t => t.Length <= 128 && !t.Any(char.IsControl));

    static bool KanaKey(string key) => key.Length is > 0 and <= 64 &&
        key.All(c => c is >= 'ぁ' and <= 'ゖ' or 'ー');

    // Preserve the first group's position, all its aliases and spelling order
    // when an edit bridges two formerly separate groups.
    static WordGroup[] Join(IEnumerable<WordGroup> input)
    {
        List<WordGroup> result = [];
        var owner = new Dictionary<string, int>(StringComparer.Ordinal);
        var removed = new HashSet<int>();
        var readings = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in input)
        {
            if (row?.Forms == null || row.Readings == null || row.Forms.Any(string.IsNullOrWhiteSpace))
                throw new JsonException();
            foreach (var key in row.Readings)
                if (string.IsNullOrEmpty(key) || key.Length > 64 || !readings.Add(key) ||
                    !(KanaKey(key) ||
                      char.IsAsciiLetter(key[0]) && key.All(char.IsAsciiLetterOrDigit))) throw new JsonException();
            var group = row with { Forms = CleanTerms(row.Forms) };
            if (group.Forms.Length == 0 || group.Forms.Length == 1 && group.Readings.Length == 0)
                throw new JsonException();
            if (!group.Alternatives) { result.Add(group); continue; }

            var matches = group.Forms.Where(owner.ContainsKey).Select(t => owner[t]).Distinct().Order().ToArray();
            int first = result.Count;
            if (matches.Length == 0) result.Add(group);
            else
            {
                first = matches[0];
                var joined = matches.Select(i => result[i]).Append(group).ToArray();
                group = new(joined.SelectMany(g => g.Forms).Distinct().ToArray(),
                    joined.SelectMany(g => g.Readings).ToArray());
                result[first] = group;
                removed.UnionWith(matches.Skip(1));
            }
            foreach (var term in group.Forms) owner[term] = first;
        }
        return result.Where((_, i) => !removed.Contains(i)).ToArray();
    }

    public bool TryAddEquivalent(string recognised, string correct) =>
        TrySaveGroup(null, [recognised, correct]);

    // A correction supplies a reading as well as two spellings. Join by either
    // spelling, and bridge to the reading's group even if Windows supplied a
    // third spelling. Never replace an explicit fixed expansion.
    public bool TryLearn(IReadOnlyList<ManualCorrection> corrections)
    {
        static bool Word(string s) => !string.IsNullOrEmpty(s) && s == s.Trim() && s.EnumerateRunes().Any(Rune.IsLetter);
        var changes = corrections.Where(c => !string.IsNullOrEmpty(c.Reading) && KanaKey(c.Reading) &&
            c.Before != c.After && Word(c.Before) && Word(c.After)).Distinct().ToArray();
        if (changes.Length == 0) return true;
        try
        {
            Update(current =>
            {
                var next = current;
                foreach (var (reading, before, after) in changes)
                {
                    var known = Array.Find(next, g => g.Readings.Contains(reading));
                    if (known != null && (!known.Alternatives ||
                        known.Forms.Contains(before) && known.Forms.Contains(after))) continue;
                    WordGroup pair = known == null ? new([before, after], reading) : new([known.Forms[0], before, after]);
                    var joined = Join([..next, pair]);
                    // A merge must not make a previously usable group too large
                    // for the candidate list or the model.
                    if (FitsIme(Array.Find(joined, g => g.Readings.Contains(reading))!.Forms)) next = joined;
                }
                return next == current ? null : next;
            });
            return true;
        }
        catch (Exception ex) when (IsDataError(ex)) { return false; }
    }

    public bool TrySaveGroup(int? index, IEnumerable<string> terms, IReadOnlyList<string>? original = null)
    {
        var forms = CleanTerms(terms);
        return forms.Length >= 2 && Edit(index, forms, original);
    }

    public bool TryRemoveGroup(int index, IReadOnlyList<string>? original = null) => Edit(index, null, original);

    bool Edit(int? index, string[]? forms, IReadOnlyList<string>? original)
    {
        if (index is int i && original == null)
        {
            if ((uint)i >= (uint)Groups.Count) return false;
            original = Groups[i];
        }
        try
        {
            Update(current =>
            {
                if (original == null) return [..current, new(forms!)];
                int at = Array.FindIndex(current, g => g.Alternatives && g.Forms.SequenceEqual(original));
                if (at < 0) throw new InvalidDataException();
                if (forms == null) return current.Where((_, n) => n != at).ToArray();
                current[at] = current[at] with { Forms = forms };
                return current;
            });
            return true;
        }
        catch (Exception ex) when (IsDataError(ex)) { return false; }
    }

    // HamType edits the whole grid. Compare its original snapshot inside the
    // writer lock, even if another process preserved the file's timestamp.
    public void Replace(IEnumerable<WordGroup> words)
    {
        Update(current =>
        {
            if (current.Length != entries.Length || current.Where((g, i) =>
                !g.Forms.SequenceEqual(entries[i].Forms) || !g.Readings.SequenceEqual(entries[i].Readings)).Any())
                throw new InvalidDataException("別のウィンドウで更新されました。開き直してください。");
            return words.ToArray();
        });
    }

    FileStream OpenWriter()
    {
        // Only retry contention while acquiring the lock, never a write.
        for (int delay = 2; ; delay *= 2)
        {
            try
            {
                return new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.Write,
                    FileShare.None, 1, FileOptions.DeleteOnClose);
            }
            catch (IOException ex) when ((ex.HResult & 0xffff) == 32 && delay <= 64) { Thread.Sleep(delay); }
        }
    }

    void Update(Func<WordGroup[], WordGroup[]?> change)
    {
        if (!Available) throw new InvalidDataException("要注意語ファイルを読み込めません。");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var writer = OpenWriter();
        var next = Load();
        if (change(next) is { } edited)
        {
            next = Join(edited);
            WriteJson(path, new { version = 1, groups = next });
        }
        Use(next, Stamp());
    }

    public static void WriteJson<T>(string path, T value)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value, Json);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
            {
                stream.Write(bytes);
                stream.Flush(true);
            }
            File.Move(temporary, path, true);
        }
        finally { File.Delete(temporary); }
    }

    public IReadOnlyList<Slot> FindMatches(string original) => Index.FindMatches(original);

    // Use only indices from a complete, valid result. Never rescan replacements.
    public static string Compose(string original, IReadOnlyList<Slot> matches, IReadOnlyList<int>? choices)
    {
        if (matches.Count != choices?.Count) return original;
        var result = new StringBuilder(original.Length);
        int index = 0;
        for (int i = 0; i < matches.Count; i++)
        {
            Slot match = matches[i];
            if ((uint)choices[i] >= (uint)match.Candidates.Count) return original;
            result.Append(original, index, match.Start - index);
            result.Append(match.Candidates[choices[i]]);
            index = match.Start + match.Source.Length;
        }
        result.Append(original, index, original.Length - index);
        return result.ToString();
    }
}
