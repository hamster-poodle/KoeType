using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace KoeType;

internal interface IDictationService
{
    IReadOnlySet<string> SpeechLanguages { get; }
    IReadOnlyList<string> Engines { get; }
    DictationCapture Start(string? speechLanguage, bool muteOtherSounds);
}

internal sealed class DictationService : IDictationService, IDisposable
{
    private readonly object gate = new();
    private readonly string assets = FindAssets();
    private readonly List<string> engines = new();
    private MultilingualRecognizer? recognizer;
    private SortedSet<string>? speechLanguages;
    private DictationCapture? current;
    private bool disposed;

    /// <summary>
    /// Language codes Start accepts as an explicit spoken language, read from the bundled models' headers.
    /// </summary>
    public IReadOnlySet<string> SpeechLanguages
    {
        get
        {
            lock (gate)
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                RequireAssets();
                return speechLanguages ??= MultilingualRecognizer.ReadSupportedLanguages(
                    Path.Combine(assets, "native"), Path.Combine(assets, "models"));
            }
        }
    }

    /// <summary>
    /// The models that transcribed the latest recording, in order of first use ("cohere").
    /// Empty until a window has been recognised. Read it after the capture completes.
    /// </summary>
    public IReadOnlyList<string> Engines
    {
        get
        {
            lock (gate)
            {
                return engines.ToArray();
            }
        }
    }

    /// <param name="speechLanguage">
    /// A code from <see cref="SpeechLanguages"/> to transcribe this recording in that language, or null
    /// (the default) to identify it from the speech. It applies to this recording only.
    /// </param>
    /// <param name="muteOtherSounds">
    /// Mute the audio outputs while the microphone records (never the microphone itself); they are restored when it stops.
    /// </param>
    public DictationCapture Start(string? speechLanguage = null, bool muteOtherSounds = false)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (current is { Completion.IsCompleted: false })
                throw new InvalidOperationException("前の音声入力を処理しています。");
            RequireAssets();
            if (speechLanguage != null && !SpeechLanguages.Contains(speechLanguage))
                throw new ArgumentException($"話し言葉「{speechLanguage}」には対応していません。", nameof(speechLanguage));

            // The spoken language is fixed for this recording and never carried to the next one.
            var language = new RecordingLanguage(speechLanguage);
            // Each recording reports its own models, whatever the previous one used.
            engines.Clear();
            // NAudio captures the creating thread's SynchronizationContext. Device-stop
            // notifications must still run while the window is closing on the UI thread.
            current = Task.Run(() => OpenCapture(language, muteOtherSounds)).GetAwaiter().GetResult();
            return current;
        }
    }

    private void RequireAssets()
    {
        if (!File.Exists(Path.Combine(assets, "models", MultilingualRecognizer.ModelFile)) ||
            !File.Exists(Path.Combine(assets, "native", "transcribe.dll")))
            throw new FileNotFoundException("音声認識に必要なファイルが見つかりません。KoeType の build.ps1 で復元できます。");
    }

    private DictationCapture OpenCapture(RecordingLanguage language, bool muteOtherSounds)
    {
        if (MicrophoneAccess.BlockedInSettings()) throw new MicrophoneAccessDeniedException();
        WasapiCapture microphone;
        try
        {
            using var devices = new MMDeviceEnumerator();
            using var input = devices.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Console);
            microphone = new WasapiCapture(input, false, 40)
            {
                WaveFormat = new WaveFormat(AudioBuffer.SampleRate, 16, 1)
            };
        }
        catch (Exception ex) when (MicrophoneAccess.IsDeviceDenial(ex))
        {
            throw new MicrophoneAccessDeniedException(ex);
        }
        catch (System.Runtime.InteropServices.COMException ex)
        {
            throw new InvalidOperationException("マイクを開けません。Windows のサウンド設定を確認してください。", ex);
        }
        // The capture owns the lease from here and releases it however the recording ends or fails to start.
        var outputMute = muteOtherSounds ? OutputMuteLease.AcquireSystem() : null;
        return new DictationCapture(microphone, (samples, token) => Recognize(samples, language, token),
            outputMute, MicrophoneAccess.BlockedInSettings);
    }

    private string Recognize(float[] samples, RecordingLanguage language, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        // Only one capture can run at a time. Keep its models warm across dictations.
        MultilingualRecognizer? engine;
        lock (gate) engine = recognizer;
        engine ??= CreateRecognizer();
        string text = engine.Transcribe(samples, language, token);
        if (engine.LastRun is { } run)
        {
            lock (gate)
            {
                if (!engines.Contains(run.Engine))
                    engines.Add(run.Engine);
            }
        }

        return text;
    }

    private MultilingualRecognizer CreateRecognizer()
    {
        // Loading takes a while; don't hold the gate. If the service was disposed meanwhile,
        // release the new engine here because Dispose has already run.
        var created = new MultilingualRecognizer(Path.Combine(assets, "native"), Path.Combine(assets, "models"));
        lock (gate)
        {
            if (!disposed && recognizer == null)
            {
                recognizer = created;
                return created;
            }
        }
        created.Dispose();
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            return recognizer!;
        }
    }

    private static string FindAssets()
    {
        var here = new DirectoryInfo(AppContext.BaseDirectory);
        if (Directory.Exists(Path.Combine(here.FullName, "native")))
            return here.FullName;
        // dotnet run uses the same assets as the published app, without copying the model.
        for (var dir = here; dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "KoeType.csproj")) && dir.Parent != null)
                return Path.Combine(dir.Parent.FullName, "app");
        return here.FullName;
    }

    public void Dispose()
    {
        DictationCapture? capture;
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            capture = current;
        }
        if (capture != null)
        {
            capture.Cancel();
            // The UI observes the result. Disposal only needs the worker to have exited.
            try { capture.Completion.GetAwaiter().GetResult(); }
            catch (Exception) when (capture.Completion.IsCanceled || capture.Completion.IsFaulted) { }
        }
        MultilingualRecognizer? engine;
        lock (gate)
        {
            engine = recognizer;
            recognizer = null;
        }
        engine?.Dispose();
    }
}
