using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace KoeType.Desktop
{
    /// <summary>
    /// Groups of spellings that sound alike, e.g. 吸収 / 給仕様 / 旧仕様. Any member found in recognised text offers the
    /// whole group as candidates. A spelling belongs to one group at most: a group that shares a spelling with another
    /// joins it. Used on the desktop UI thread, including the recognition completion callback.
    /// </summary>
    internal sealed class CorrectionDictionary
    {
        private readonly string path;
        private IReadOnlyList<IReadOnlyList<string>> groups = Array.Empty<IReadOnlyList<string>>();
        private Dictionary<string, IReadOnlyList<string>> owner = new(StringComparer.Ordinal);
        private string[] longestFirst = Array.Empty<string>();

        public bool Available { get; private set; } = true;

        public IReadOnlyList<IReadOnlyList<string>> Groups => groups;

        public CorrectionDictionary(string? path = null)
        {
            this.path = path ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "KoeType", "dictionary.json");
            try
            {
                Use(Read(File.ReadAllText(this.path)));
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
            {
                Available = false; // Never overwrite an unreadable dictionary.
            }
        }

        /// <summary>
        /// {"groups": [["吸収", "給仕様", "旧仕様"], …]}. A file of single pairs {"使用書": "仕様書", …} from earlier
        /// versions reads as groups in its own order, each pair joining both spellings; it is rewritten on the next change.
        /// </summary>
        private static List<IReadOnlyList<string>> Read(string json)
        {
            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw new JsonException();
            var raw = new List<string[]>();
            if (root.TryGetProperty("groups", out JsonElement list))
            {
                if (list.ValueKind != JsonValueKind.Array) throw new JsonException();
                foreach (JsonElement group in list.EnumerateArray())
                {
                    if (group.ValueKind != JsonValueKind.Array) throw new JsonException();
                    string[] terms = group.EnumerateArray().Select(t => t.GetString() ?? throw new JsonException()).ToArray();
                    if (terms.Length < 2 || terms.Any(string.IsNullOrWhiteSpace)) throw new JsonException();
                    raw.Add(terms);
                }
            }
            else
            {
                foreach (JsonProperty pair in root.EnumerateObject())
                {
                    string? replacement = pair.Value.ValueKind == JsonValueKind.String ? pair.Value.GetString() : null;
                    if (string.IsNullOrWhiteSpace(pair.Name) || string.IsNullOrWhiteSpace(replacement) || pair.Name == replacement)
                        throw new JsonException();
                    raw.Add(new[] { pair.Name, replacement });
                }
            }
            return Join(raw);
        }

        /// <summary>
        /// Trims spellings, drops repeats and joins groups that share a spelling, in order: a group keeps the position of
        /// its earliest member and new spellings are appended. Groups left with one spelling are dropped.
        /// </summary>
        internal static List<IReadOnlyList<string>> Join(IEnumerable<IEnumerable<string>> input)
        {
            var result = new List<List<string>>();
            var member = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (IEnumerable<string> group in input)
            {
                string[] terms = group.Select(t => t.Trim()).Where(t => t.Length != 0).Distinct(StringComparer.Ordinal).ToArray();
                List<string>? target = null;
                foreach (string term in terms)
                {
                    if (!member.TryGetValue(term, out List<string>? other) || ReferenceEquals(other, target)) continue;
                    if (target == null)
                    {
                        target = other;
                        continue;
                    }
                    // Keep the earlier group; the later one moves into it.
                    if (result.IndexOf(other) < result.IndexOf(target)) (target, other) = (other, target);
                    foreach (string moved in other)
                    {
                        target.Add(moved);
                        member[moved] = target;
                    }
                    result.Remove(other);
                }
                if (target == null)
                {
                    target = new List<string>();
                    result.Add(target);
                }
                foreach (string term in terms)
                {
                    if (member.ContainsKey(term)) continue;
                    target.Add(term);
                    member[term] = target;
                }
            }
            return result.Where(g => g.Count >= 2).Select(g => (IReadOnlyList<string>)g.ToArray()).ToList();
        }

        private void Use(List<IReadOnlyList<string>> next)
        {
            groups = next;
            owner = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
            foreach (IReadOnlyList<string> group in next)
                foreach (string term in group) owner[term] = group;
            // Longest first; equal lengths in ordinal order so the scan never depends on the file's order.
            longestFirst = owner.Keys.OrderByDescending(t => t.Length).ThenBy(t => t, StringComparer.Ordinal).ToArray();
        }

        /// <summary>The spellings an editor's fields hold: trimmed, without blanks or repeats, in field order.</summary>
        public static IReadOnlyList<string> CleanTerms(IEnumerable<string> fields) =>
            fields.Select(t => t.Trim()).Where(t => t.Length != 0).Distinct(StringComparer.Ordinal).ToArray();

        /// <summary>From History: the recognised and the correct spelling become one group (joining any group of either).</summary>
        public bool TryAddEquivalent(string recognised, string correct)
        {
            string a = recognised.Trim(), b = correct.Trim();
            if (a.Length == 0 || b.Length == 0 || a == b) return false;
            return Save(Join(groups.Append(new[] { a, b })));
        }

        /// <summary>Replaces the group at <paramref name="index"/> (or adds one when null) with at least two spellings.</summary>
        public bool TrySaveGroup(int? index, IEnumerable<string> terms)
        {
            IReadOnlyList<string> edited = CleanTerms(terms);
            if (edited.Count < 2 || (index is int i && (i < 0 || i >= groups.Count))) return false;
            var next = groups.Select(g => (IEnumerable<string>)g).ToList();
            if (index is int at) next[at] = edited;
            else next.Add(edited);
            return Save(Join(next));
        }

        public bool TryRemoveGroup(int index)
        {
            if (index < 0 || index >= groups.Count) return false;
            var next = groups.Where((_, i) => i != index).ToList();
            return Save(next);
        }

        /// <summary>Written to a temporary file, flushed and moved over the old one; on any failure the old file stays.</summary>
        private bool Save(List<IReadOnlyList<string>> next)
        {
            if (!Available) return false;
            string full = Path.GetFullPath(path);
            string temp = full + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                byte[] json = JsonSerializer.SerializeToUtf8Bytes(new { groups = next },
                    new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
                {
                    stream.Write(json);
                    stream.Flush(true);
                }
                File.Move(temp, full, true);
                Use(next);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return false;
            }
            finally
            {
                try { File.Delete(temp); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }

        /// <summary>
        /// Literal, ordinal, non-overlapping matches from the left; at each position the longest spelling wins. Nothing
        /// is replaced here: each match offers its group, starting with the recognised spelling.
        /// </summary>
        public IReadOnlyList<DictionaryMatch> FindMatches(string original)
        {
            if (owner.Count == 0 || original.Length == 0) return Array.Empty<DictionaryMatch>();
            var found = new List<DictionaryMatch>();
            int index = 0;
            while (index < original.Length)
            {
                string? match = null;
                foreach (string term in longestFirst)
                {
                    if (original.AsSpan(index).StartsWith(term, StringComparison.Ordinal))
                    {
                        match = term;
                        break;
                    }
                }
                if (match == null)
                {
                    index++;
                    continue;
                }
                IReadOnlyList<string> group = owner[match];
                int at = IndexOf(group, match);
                // The recognised spelling, then the rest of its group in order, wrapping around.
                string[] candidates = Enumerable.Range(0, group.Count).Select(k => group[(at + k) % group.Count]).ToArray();
                found.Add(new DictionaryMatch(index, match, candidates));
                index += match.Length;
            }
            return found;
        }

        private static int IndexOf(IReadOnlyList<string> group, string term)
        {
            for (int i = 0; i < group.Count; i++)
                if (group[i] == term) return i;
            return -1;
        }

        /// <summary>Apply confident spellings once. Rebase the remaining matches without matching the new text again.</summary>
        public static (string Text, IReadOnlyList<DictionaryMatch> Pending) ApplyDecisions(
            string original, IReadOnlyList<DictionaryMatch> matches, IReadOnlyList<int?> decisions)
        {
            if (matches.Count != decisions.Count) return (original, matches);
            var pending = new List<DictionaryMatch>();
            var choices = new int[matches.Count];
            int shift = 0;
            for (int i = 0; i < matches.Count; i++)
            {
                DictionaryMatch match = matches[i];
                if (decisions[i] is int pick)
                {
                    if ((uint)pick >= (uint)match.Candidates.Count) return (original, matches);
                    choices[i] = pick;
                    shift += match.Candidates[pick].Length - match.Source.Length;
                }
                else pending.Add(match with { Start = match.Start + shift });
            }
            return (Compose(original, matches, choices), pending);
        }

        /// <summary>The original text with each match spelled as its chosen candidate (0 = as recognised).</summary>
        public static string Compose(string original, IReadOnlyList<DictionaryMatch> matches, IReadOnlyList<int> choices)
        {
            if (matches.Count != choices.Count) throw new ArgumentException("One choice per match is required.", nameof(choices));
            var result = new StringBuilder(original.Length);
            int index = 0;
            for (int i = 0; i < matches.Count; i++)
            {
                DictionaryMatch match = matches[i];
                result.Append(original, index, match.Start - index);
                result.Append(match.Candidates[choices[i]]);
                index = match.Start + match.Source.Length;
            }
            result.Append(original, index, original.Length - index);
            return result.ToString();
        }
    }

    /// <summary>A spelling found in the text; <see cref="Candidates"/> starts with it, followed by its group.</summary>
    internal sealed record DictionaryMatch(int Start, string Source, IReadOnlyList<string> Candidates);
}
