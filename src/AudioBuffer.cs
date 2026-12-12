using System;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace KoeType;

// The microphone writes 16-bit mono PCM. Recognition reads independently, so a slow
// decode can't lose the next sentence or grow an unbounded queue of audio in RAM.
internal sealed class AudioBuffer : IDisposable
{
    internal const int SampleRate = 16000;
    // The language identifier scores at most 30 s per call; each window keeps its sentences together.
    private const int WindowSamples = 30 * SampleRate;
    private const int WindowBytes = WindowSamples * sizeof(short);
    private const int LevelReleaseMs = 360;
    private readonly FileStream spool = new(
        Path.Combine(Path.GetTempPath(), $"KoeType-{Guid.NewGuid():N}.pcm"),
        FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1,
        FileOptions.RandomAccess | FileOptions.DeleteOnClose);
    private readonly object gate = new();
    private long writtenBytes;
    private long wakeAt = WindowBytes;
    private long levelFadeEnd;
    private bool complete;
    private Exception? error;

    // Each packet can lift the meter immediately. A quiet or stalled stream fades to zero
    // without a timer or a lock on the UI thread; the remaining time encodes the current level.
    public float InputLevel => Math.Clamp((Volatile.Read(ref levelFadeEnd) - Environment.TickCount64) / (float)LevelReleaseMs, 0f, 1f);

    public void Append(byte[] pcm, int count)
    {
        if (count == 0) return;
        if (count % sizeof(short) != 0)
            throw new InvalidDataException("マイクの音声データが途中で途切れました。");
        lock (gate)
        {
            if (complete) throw new InvalidOperationException("録音は終了しています。");
            ReadOnlySpan<byte> packet = pcm.AsSpan(0, count);
            RandomAccess.Write(spool.SafeFileHandle, packet, writtenBytes);
            writtenBytes += count;
            UpdateInputLevel(MemoryMarshal.Cast<byte, short>(packet));
            if (writtenBytes >= wakeAt) Monitor.Pulse(gate);
        }
    }

    private void UpdateInputLevel(ReadOnlySpan<short> samples)
    {
        // Map -54 to -14 dBFS onto the visual range. Use only the PCM already being recorded.
        double meanSquare = (double)Energy(samples) / samples.Length;
        double db = 10 * Math.Log10(Math.Max(1d, meanSquare) / (32768d * 32768d));
        double level = Math.Clamp((db + 54) / 40, 0d, 1d);
        long fadeEnd = Environment.TickCount64 + (long)Math.Round(level * LevelReleaseMs);
        if (fadeEnd > levelFadeEnd) Volatile.Write(ref levelFadeEnd, fadeEnd);
    }

    public void Complete(Exception? failure)
    {
        lock (gate)
        {
            error = failure;
            complete = true;
            Volatile.Write(ref levelFadeEnd, 0);
            Monitor.PulseAll(gate);
        }
    }

    public string Transcribe(Func<float[], CancellationToken, string> recognize, CancellationToken token)
    {
        var text = new StringBuilder();
        try
        {
            TranscribeInto(text, recognize, token);
        }
        catch (Exception ex) when (text.Length > 0 && ex is not OperationCanceledException && !token.IsCancellationRequested)
        {
            // Never auto-insert an incomplete dictation, but don't lose earlier minutes of speech either.
            throw new PartialDictationException(text.ToString(), ex);
        }
        return text.ToString();
    }

    private void TranscribeInto(StringBuilder text, Func<float[], CancellationToken, string> recognize, CancellationToken token)
    {
        long offset = 0;
        IncompleteTranscriptException? incomplete = null;
        Exception? captureError;
        while (true)
        {
            int byteCount;
            bool last;
            lock (gate)
            {
                wakeAt = offset + WindowBytes;
                while (!complete && writtenBytes < wakeAt)
                    Monitor.Wait(gate);
                token.ThrowIfCancellationRequested();
                captureError = error;
                byteCount = (int)Math.Min(WindowBytes, writtenBytes - offset);
                last = complete && writtenBytes - offset <= WindowBytes;
            }
            if (byteCount == 0) break;
            var pcm = new short[byteCount / sizeof(short)];
            ReadExactly(pcm, offset);
            int used = last ? pcm.Length : FindQuietCut(pcm);
            offset += used * sizeof(short);
            // Recognize whole windows: the recording's language is decided from all the speech
            // in the first one, and each window keeps its sentences together for context.
            var window = pcm.AsSpan(0, used);
            if (HasSignal(window))
            {
                token.ThrowIfCancellationRequested();
                var samples = new float[window.Length];
                for (int i = 0; i < samples.Length; i++) samples[i] = window[i] / 32768f;
                string piece;
                try { piece = recognize(samples, token).Trim(); }
                catch (IncompleteTranscriptException ex)
                {
                    piece = ex.PartialText.Trim();
                    incomplete ??= ex;
                }
                if (piece.Length != 0)
                {
                    if (text.Length != 0 && NeedsWordSpace(text[^1], piece[0]))
                        text.Append(' ');
                    text.Append(piece);
                }
            }
            if (last) break;
        }
        token.ThrowIfCancellationRequested();
        if (captureError != null)
            throw new IOException("録音を続けられませんでした: " + captureError.Message, captureError);
        if (incomplete != null)
            throw new InvalidDataException("一部の区間を最後まで文字にできませんでした。", incomplete);
    }

    // The decoder trims each window. Rejoin words and sentences in spaced scripts
    // (including Hangul), without inserting spaces into Chinese or Japanese.
    internal static bool NeedsWordSpace(char previous, char next)
    {
        var nextCategory = char.GetUnicodeCategory(next);
        if (!char.IsLetterOrDigit(next) && next is not ('¿' or '¡')
            && nextCategory is not (UnicodeCategory.OpenPunctuation or UnicodeCategory.InitialQuotePunctuation))
            return false;

        // "はい。 Next time." and "Next time. 明日です。" are separate sentences.
        if (previous is '。' or '！' or '？') return !IsHanOrKana(next);
        if (previous is '.' or '!' or '?') return true;
        if (IsHanOrKana(previous) || IsHanOrKana(next) || previous == '’') return false;
        return char.IsLetterOrDigit(previous)
            || previous is ',' or ':' or ';' or '…' or '،' or '؛' or '؟'
            || char.GetUnicodeCategory(previous) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark
                or UnicodeCategory.ClosePunctuation or UnicodeCategory.FinalQuotePunctuation;
    }

    private static bool IsHanOrKana(char c) =>
        c is >= '\u3000' and <= '\u30ff' or >= '\u31f0' and <= '\u31ff' // CJK punctuation and kana
            or >= '\u3400' and <= '\u9fff' or >= '\uf900' and <= '\ufaff' // Han
            or >= '\uff61' and <= '\uff9f'; // half-width kana and punctuation

    private void ReadExactly(short[] pcm, long offset)
    {
        var bytes = MemoryMarshal.AsBytes(pcm.AsSpan());
        while (!bytes.IsEmpty)
        {
            int n = RandomAccess.Read(spool.SafeFileHandle, bytes, offset);
            if (n == 0) throw new EndOfStreamException("録音データの読み出しが中断されました。");
            bytes = bytes[n..];
            offset += n;
        }
    }

    private static int FindQuietCut(short[] pcm)
    {
        // Match the model's window: cut at a quiet 100 ms interval between 25 and 30 s.
        const int frame = SampleRate / 10;
        int cut = pcm.Length;
        long minimum = long.MaxValue;
        for (int i = 25 * SampleRate; i + frame <= pcm.Length; i += frame)
        {
            long energy = Energy(pcm.AsSpan(i, frame));
            if (energy <= minimum)
            {
                minimum = energy;
                cut = i + frame / 2;
            }
        }
        return cut;
    }

    private static bool HasSignal(ReadOnlySpan<short> pcm)
    {
        // Skip digital silence / isolated clicks. 32 counts RMS is about -60 dBFS.
        const int frame = SampleRate / 50;
        int activeFrames = 0;
        for (int i = 0; i + frame <= pcm.Length; i += frame)
            if (Energy(pcm.Slice(i, frame)) >= 32L * 32 * frame && ++activeFrames >= 3)
                return true;
        return false;
    }

    private static long Energy(ReadOnlySpan<short> frame)
    {
        long sum = 0;
        foreach (int sample in frame) sum += (long)sample * sample;
        return sum;
    }

    public void Dispose() => spool.Dispose();
}

internal sealed class PartialDictationException : Exception
{
    public PartialDictationException(string partialText, Exception inner)
        : base("音声入力が一部だけ完了しました。直前の結果を確認してコピーできます。", inner)
    {
        PartialText = partialText;
    }

    public string PartialText { get; }
}
