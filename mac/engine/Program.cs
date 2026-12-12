using KoeType;
using System.Text;

// AVAudioRecorder writes mono 16 kHz signed PCM. Walk RIFF chunks: Apple's
// recorder can include padding/metadata between fmt and data.
try
{
    if (args.Length < 2) throw new ArgumentException("音声ファイルとモデルの場所が必要です。");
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
