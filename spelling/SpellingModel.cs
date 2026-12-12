using System.Text;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace KoeType.Spelling;

public record Slot(int Start, string Source, IReadOnlyList<string> Candidates);

// A decision contains indices only. The host assembles the final text from its own dictionary.
public sealed class SpellingModel : IDisposable
{
    readonly InferenceSession session;
    readonly Dictionary<int,int> chars;
    readonly Dictionary<(int,int),(int Rank,int Token)> merges;
    readonly int[] background, bytes;

    public SpellingModel(string folder)
    {
        using var r = new BinaryReader(File.OpenRead(Path.Combine(folder, "mmbert.bpe")));
        if (r.ReadInt32() != 0x31424D4B) throw new InvalidDataException();
        background = Enumerable.Range(0, 2048).Select(_ => r.ReadInt32()).ToArray();
        bytes = Enumerable.Range(0, 256).Select(_ => r.ReadInt32()).ToArray();
        int count = r.ReadInt32();
        chars = new(count);
        for (int i = 0; i < count; i++) chars.Add(r.ReadInt32(), r.ReadInt32());
        count = r.ReadInt32();
        merges = new(count);
        for (int i = 0; i < count; i++) merges.Add((r.ReadInt32(), r.ReadInt32()), (i, r.ReadInt32()));
        using var options = new SessionOptions { IntraOpNumThreads = Math.Min(4, Environment.ProcessorCount) };
        options.AddSessionConfigEntry("session.force_spinning_stop", "1");
        session = new InferenceSession(Path.Combine(folder, "mmbert.onnx"), options);
        // Both hosts load in the background. Pay the first ONNX run cost before
        // reporting readiness, outside the first dictation's time budget.
        try { Choose("a", [new Slot(0, "a", ["a", "b"])]); }
        catch { session.Dispose(); throw; }
    }

    public void Dispose() => session.Dispose();

    // mmBERT uses metaspace BPE. Never add a space at an internal mask boundary.
    int[] Encode(string part)
    {
        var result = new List<int>();
        var word = new List<int>();
        void Flush()
        {
            while (word.Count > 1)
            {
                int best = int.MaxValue, index = -1, token = 0;
                for (int i = 1; i < word.Count; i++)
                    if (merges.TryGetValue((word[i-1], word[i]), out var m) && m.Rank < best)
                        (best, index, token) = (m.Rank, i, m.Token);
                if (index < 0) break;
                word[index-1] = token;
                word.RemoveAt(index);
            }
            result.AddRange(word);
            word.Clear();
        }
        foreach (Rune rune in part.EnumerateRunes())
        {
            int c = rune.Value == ' ' ? '▁' : rune.Value;
            if (c == '▁') Flush();
            if (chars.TryGetValue(c, out int id)) word.Add(id);
            else foreach (byte b in Encoding.UTF8.GetBytes(rune.ToString())) word.Add(bytes[b]);
        }
        Flush();
        return result.ToArray();
    }

    static bool Word(char c) => c == '_' || char.IsLetterOrDigit(c) &&
        !(c is >= '\u3040' and <= '\u30ff' or >= '\u3400' and <= '\u9fff' or >= '\uac00' and <= '\ud7af');

    // A singleton is final. Only close calls return the complete group in preference
    // order. Neither host needs the model's scores or a second inference.
    public int[][]? Choose(string text, IReadOnlyList<Slot> slots)
    {
        if (slots.Count == 0 || text.Length > 2048) return null;
        var indices = new List<int>();
        var result = new int[slots.Count][];
        int cursor = 0;
        for (int i = 0; i < slots.Count; i++)
        {
            var s = slots[i];
            int end = s.Start + s.Source.Length;
            if (s.Start < cursor || s.Source.Length == 0 || s.Start > text.Length-s.Source.Length ||
                text[s.Start..end] != s.Source || s.Candidates.Count is < 2 or > 32 ||
                !s.Candidates.Contains(s.Source) || s.Candidates.Any(w => w.Length is 0 or > 128)) return null;
            if ((s.Start > 0 && Word(s.Source[0]) && Word(text[s.Start-1])) ||
                (end < text.Length && Word(s.Source[^1]) && Word(text[end])))
                result[i] = [s.Candidates.Index().First(c => c.Item == s.Source).Index];
            else indices.Add(i);
            cursor = end;
        }
        if (indices.Count > 128) return null;
        if (indices.Count == 0) return result;
        if (indices.Count == slots.Count) return Rank(text, slots);
        var picks = Rank(text, indices.Select(i => slots[i]).ToArray());
        if (picks == null) return null;
        for (int i = 0; i < indices.Count; i++) result[indices[i]] = picks[i];
        return result;
    }

    record Option(int Position, int[] Tokens);

    int[][]? Rank(string text, IReadOnlyList<Slot> slots)
    {
        var rows = new List<int[]>();
        var positions = new List<(int Row,int At)>();
        var groups = new Option[slots.Count][];
        bool mixed = false;
        var encoded = slots.Select(s => {
            string prefix = s.Start == 0 || text[s.Start-1] == ' ' ? " " : "";
            return s.Candidates.Select(c => Encode(prefix + c)).ToArray();
        }).ToArray();
        if (encoded.Any(group => group.Any(t => t.Length is 0 or > 32 || t.Contains(3)))) return null;
        // All single-token slots share one sentence, even if a different
        // occurrence needs multiple mask lengths (e.g. a leading space).
        var joint = new List<int> { 2 };
        int cursor = 0;
        for (int i = 0; i < slots.Count; i++)
        {
            if (encoded[i].Any(t => t.Length != 1)) continue;
            var s = slots[i];
            string part = text[cursor..s.Start];
            if (cursor == 0 && !part.StartsWith(' ')) part = " " + part;
            joint.AddRange(Encode(part.EndsWith(' ') ? part[..^1] : part));
            int position = positions.Count;
            groups[i] = encoded[i].Select(t => new Option(position, t)).ToArray();
            positions.Add((0, joint.Count));
            joint.Add(4);
            cursor = s.Start + s.Source.Length;
        }
        if (positions.Count != 0)
        {
            joint.AddRange(Encode(text[cursor..]));
            joint.Add(1);
            rows.Add(joint.ToArray());
        }
        for (int i = 0; i < slots.Count; i++)
        {
            if (groups[i] != null) continue;
            var s = slots[i];
            string left = text[..s.Start];
            if (!left.StartsWith(' ')) left = " " + left;
            int[] before = [2, ..Encode(left.EndsWith(' ') ? left[..^1] : left)];
            int[] after = [..Encode(text[(s.Start+s.Source.Length)..]), 1];
            var lengths = new Dictionary<int,int>();
            var choices = new List<Option>();
            foreach (var tokens in encoded[i])
            {
                int n = tokens.Length;
                if (!lengths.TryGetValue(n, out int pos))
                {
                    if (rows.Count >= 24 || positions.Count+n > 128 || before.Length+n+after.Length > 512) return null;
                    lengths[n] = pos = positions.Count;
                    for (int k = 0; k < n; k++) positions.Add((rows.Count, before.Length+k));
                    rows.Add([..before, ..Enumerable.Repeat(4,n), ..after]);
                }
                choices.Add(new(pos,tokens));
            }
            mixed |= lengths.Count > 1;
            groups[i] = choices.ToArray();
        }
        int width = rows.Max(r => r.Length);
        if (width > 512 || rows.Count*width > 2048) return null;
        var ids = new DenseTensor<long>([rows.Count, width]);
        var mask = new DenseTensor<long>([rows.Count, width]);
        for (int i = 0; i < rows.Count; i++)
            for (int j = 0; j < rows[i].Length; j++)
            {
                ids[i,j] = rows[i][j];
                mask[i,j] = 1;
            }
        var pool = groups.SelectMany(g => g).SelectMany(o => o.Tokens).ToHashSet();
        if (mixed)
        {
            pool.UnionWith(background);
            pool.UnionWith(rows.SelectMany(r => r));
        }
        int[] vocab = pool.Order().ToArray();
        var columns = vocab.Index().ToDictionary(x => x.Item, x => x.Index);
        static DenseTensor<long> Vector(IEnumerable<int> values)
        {
            var data = values.Select(v => (long)v).ToArray();
            return new(data, [data.Length]);
        }
        using var output = session.Run(new[] {
            NamedOnnxValue.CreateFromTensor("input_ids", ids),
            NamedOnnxValue.CreateFromTensor("attention_mask", mask),
            NamedOnnxValue.CreateFromTensor("positions", Vector(positions.Select(p => p.Row*width+p.At))),
            NamedOnnxValue.CreateFromTensor("vocab_ids", Vector(vocab))
        });
        var scores = output.First().AsTensor<float>().ToArray();
        // For different mask lengths, normalize each position against common and input tokens.
        if (mixed)
            for (int offset = 0; offset < scores.Length; offset += vocab.Length)
            {
                Span<float> row = scores.AsSpan(offset, vocab.Length);
                float max = float.NegativeInfinity;
                foreach (float x in row) max = Math.Max(max, x);
                double sum = 0;
                foreach (float x in row) sum += Math.Exp(x-max);
                float norm = max + (float)Math.Log(sum);
                for (int j = 0; j < row.Length; j++) row[j] -= norm;
            }
        double Score(Option o) => o.Tokens.Select((t,j) =>
            (double)scores[(o.Position+j)*vocab.Length+columns[t]]).Average();
        var picks = new int[groups.Length][];
        for (int i = 0; i < groups.Length; i++)
        {
            var values = groups[i].Select(Score).ToArray();
            if (values.Any(x => !double.IsFinite(x))) return null;
            var order = Enumerable.Range(0, values.Length)
                .OrderByDescending(j => values[j])
                .ThenByDescending(j => slots[i].Candidates[j] == slots[i].Source).ToArray();
            const double closeMargin = .5;
            picks[i] = values[order[0]] - values[order[1]] <= closeMargin ? order : [order[0]];
        }
        return picks;
    }
}
