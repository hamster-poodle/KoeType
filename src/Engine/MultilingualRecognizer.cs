using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace KoeType;

/// <summary>Use Cohere's native auto mode for every window unless the recording has a language hint.</summary>
internal sealed class MultilingualRecognizer : IDisposable
{
    internal const string ModelFile = "cohere-transcribe-2.0-nano-Q8_0.gguf";
    private readonly LocalRecognizer model;
    private readonly object gate = new();

    public MultilingualRecognizer(string nativeDirectory, string modelDirectory)
    {
        model = new LocalRecognizer(nativeDirectory, Path.Combine(modelDirectory, ModelFile));
    }

    public static SortedSet<string> ReadSupportedLanguages(string nativeDirectory, string modelDirectory) =>
        new(LocalRecognizer.ReadLanguages(nativeDirectory, Path.Combine(modelDirectory, ModelFile)), StringComparer.Ordinal);

    public RecognizedRun? LastRun { get; private set; }

    public string Transcribe(float[] samples, RecordingLanguage recording, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(samples);
        lock (gate)
        {
            LastRun = null;
            cancellation.ThrowIfCancellationRequested();
            if (recording.Requested is string code && !Array.Exists(model.Languages, s => s == code))
                throw new ArgumentException($"話し言葉「{code}」には対応していません。", nameof(recording));

            if (!HasAudio(samples)) return string.Empty;
            var timer = Stopwatch.StartNew();
            string text = model.Transcribe(samples, recording.Requested, cancellation).Trim();
            if (recording.Requested is null or "ja")
                text = SpokenParentheses.Resolve(text, samples, model, cancellation);
            // The cohere_v2 decoder does not return a detected language code.
            LastRun = new RecognizedRun(recording.Requested, samples.Length / 16000.0, timer.ElapsedMilliseconds);
            return text;
        }
    }

    private static bool HasAudio(float[] samples)
    {
        // Skip silence before decoding. At least one 20 ms frame must exceed 48 PCM16 RMS.
        const int frame = 320;
        const double threshold = frame * (48.0 / 32768) * (48.0 / 32768);
        double energy = 0;
        for (int i = 0; i < samples.Length; i++)
        {
            if (!float.IsFinite(samples[i]))
                throw new ArgumentException($"音声データに数値でない値（NaN/無限大）が含まれています（位置 {i}）。", nameof(samples));
            energy += (double)samples[i] * samples[i];
            if ((i + 1) % frame != 0) continue;
            if (energy > threshold) return true; // LocalRecognizer validates the entire buffer before inference.
            energy = 0;
        }
        return false;
    }

    public void Dispose() => model.Dispose();
}

internal sealed record RecordingLanguage(string? Requested)
{
    public RecordingLanguage() : this((string?)null) { }
}

internal sealed record RecognizedRun(string? Language, double Seconds, long Milliseconds)
{
    public string Engine => "cohere";
}
