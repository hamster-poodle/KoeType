using KoeType;
using System.Text;
using System.Text.Json;
using Hamster.Spelling;

// AVAudioRecorder writes mono 16 kHz signed PCM. Walk RIFF chunks: Apple's
// recorder can include padding/metadata between fmt and data.
try
{
    if (args.Length < 2) throw new ArgumentException("音声ファイルとモデルの場所が必要です。");
    if (args[0] == "--spelling")
    {
        using var model = new SpellingModel(Path.Combine(args[1], "models"));
        Console.InputEncoding = Console.OutputEncoding = new UTF8Encoding(false);
        Console.WriteLine("ready");
        while (Console.ReadLine() is string line)
        {
            try
            {
                using var input = JsonDocument.Parse(line);
                if (input.RootElement.ValueKind == JsonValueKind.Object)
                {
                    string raw = input.RootElement.GetProperty("kana").GetString()!;
                    var groups = input.RootElement.GetProperty("groups").Deserialize<string[][]>()!;
                    var plan = model.RestoreKana(raw, new SpellingIndex(groups));
                    Console.WriteLine(plan == null ? "[]" :
                        JsonSerializer.Serialize(new { text = plan.Text, ranks = plan.Ranks }));
                    continue;
                }
                var slots = new List<Slot>();
                var text = new StringBuilder();
                foreach (var segment in input.RootElement.EnumerateArray())
                {
                    string source = segment.GetProperty("text").GetString()!;
                    if (segment.TryGetProperty("options", out var options))
                        slots.Add(new(text.Length, source, options.Deserialize<string[]>()!));
                    text.Append(source);
                }
                Console.WriteLine(JsonSerializer.Serialize(model.Choose(text.ToString(), slots) ?? []));
            }
            catch (Exception) { Console.WriteLine("[]"); }
        }
        return 0;
    }
    using var stream = File.OpenRead(args[0]);
    using var reader = new BinaryReader(stream);
    string Tag() => Encoding.ASCII.GetString(reader.ReadBytes(4));
    if (Tag() != "RIFF") throw new InvalidDataException("RIFFがありません。");
    reader.ReadUInt32();
    if (Tag() != "WAVE") throw new InvalidDataException("WAVE形式ではありません。");
    bool pcm = false, found = false;
    while (stream.Position + 8 <= stream.Length)
    {
        string tag = Tag();
        uint size = reader.ReadUInt32();
        long end = stream.Position + size;
        if (end > stream.Length) throw new EndOfStreamException();
        if (tag == "fmt " && size >= 16)
        {
            pcm = reader.ReadUInt16() == 1 && reader.ReadUInt16() == 1 &&
                reader.ReadUInt32() == 16000 && reader.ReadUInt32() == 32000 &&
                reader.ReadUInt16() == 2 && reader.ReadUInt16() == 16;
        }
        if (tag == "data")
        {
            if (!pcm || size % 2 != 0) throw new InvalidDataException("16 kHz・モノラルPCMの録音が必要です。");
            using var engine = new MultilingualRecognizer(Path.Combine(args[1], "native"), Path.Combine(args[1], "models"));
            var language = new RecordingLanguage(args.Length > 2 ? args[2] : null);
            var result = new List<string>();
            while (stream.Position < end)
            {
                var samples = new float[Math.Min(480000, (end - stream.Position) / 2)];
                for (int i = 0; i < samples.Length; i++) samples[i] = reader.ReadInt16() / 32768f;
                string text = engine.Transcribe(samples, language, CancellationToken.None);
                if (text.Length != 0) result.Add(text);
            }
            Console.OutputEncoding = new UTF8Encoding(false);
            Console.Write(string.Join(" ", result));
            found = true;
            break;
        }
        stream.Position = end + (size & 1);
    }
    if (!found) throw new InvalidDataException("録音データがありません。");
    return 0;
}
catch (Exception e) { Console.Error.WriteLine(e.Message); return 1; }
