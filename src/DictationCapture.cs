using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using NAudio.Wave;

namespace KoeType;

internal sealed class DictationCapture
{
    private readonly object gate = new();
    private readonly IWaveIn microphone;
    private readonly Func<bool>? accessBlocked;
    private readonly AudioBuffer buffer;
    private readonly OutputMuteLease? outputMute;
    private readonly CancellationTokenSource cancellation = new();
    private readonly TaskCompletionSource microphoneClosed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool stopping;
    private bool closed;
    private bool finished;

    public Task<string> Completion { get; }
    public Task RecordingEnded => microphoneClosed.Task;
    public float InputLevel => buffer.InputLevel;

    /// <summary>
    /// Why other sounds were not (all) muted or unmuted, in the Japanese source form; null when there was nothing to
    /// report or muting was off. Complete once <see cref="RecordingEnded"/> has completed.
    /// </summary>
    public string? OutputMuteProblem => outputMute?.Problem;

    /// <param name="outputMute">Other sounds muted for this recording; released when the microphone closes, before <see cref="RecordingEnded"/>.</param>
    internal DictationCapture(IWaveIn microphone, Func<float[], CancellationToken, string> recognize,
        OutputMuteLease? outputMute = null, Func<bool>? accessBlocked = null)
    {
        this.microphone = microphone;
        this.accessBlocked = accessBlocked;
        this.outputMute = outputMute;
        try
        {
            buffer = new AudioBuffer();
            microphone.DataAvailable += OnData;
            microphone.RecordingStopped += OnStopped;
            try { microphone.StartRecording(); }
            catch (Exception ex) when (MicrophoneAccess.IsDeviceDenial(ex) || accessBlocked?.Invoke() == true)
            {
                throw new MicrophoneAccessDeniedException(ex);
            }
        }
        catch
        {
            outputMute?.Dispose();
            microphone.DataAvailable -= OnData;
            microphone.RecordingStopped -= OnStopped;
            microphone.Dispose();
            buffer?.Dispose();
            cancellation.Dispose();
            throw;
        }
        Completion = Task.Run(() => TranscribeAndCloseAsync(recognize));
    }

    private void OnData(object? sender, WaveInEventArgs e) => buffer.Append(e.Buffer, e.BytesRecorded);

    private void OnStopped(object? sender, StoppedEventArgs e)
    {
        Exception? error = e.Exception;
        if (MicrophoneAccess.IsDeviceDenial(error))
            error = new MicrophoneAccessDeniedException(error);
        lock (gate)
        {
            if (closed) return;
            closed = true;
            if (error == null && !stopping)
                error = new IOException("録音中に入力デバイスが切断されました。");
        }
        // Other sounds come back as soon as the microphone stops, whatever happens to the recognition.
        outputMute?.Dispose();
        try
        {
            microphone.DataAvailable -= OnData;
            microphone.RecordingStopped -= OnStopped;
            microphone.Dispose();
            // Revoking access can also look like an unplug or a silent stream.
            // Keep any decoded prefix in history rather than typing it as a complete sentence.
            if (error is not MicrophoneAccessDeniedException && accessBlocked?.Invoke() == true)
                error = new MicrophoneAccessDeniedException(error);
        }
        catch (Exception ex) { error ??= ex; }
        finally
        {
            buffer.Complete(error);
            microphoneClosed.TrySetResult();
        }
    }

    private async Task<string> TranscribeAndCloseAsync(Func<float[], CancellationToken, string> recognize)
    {
        try
        {
            return buffer.Transcribe(recognize, cancellation.Token);
        }
        finally
        {
            Stop();
            await microphoneClosed.Task.ConfigureAwait(false);
            buffer.Dispose();
            lock (gate)
            {
                finished = true;
                cancellation.Dispose();
            }
        }
    }

    public void Stop()
    {
        lock (gate)
        {
            if (stopping || closed) return;
            stopping = true;
        }
        try { microphone.StopRecording(); }
        catch (Exception ex) { OnStopped(microphone, new StoppedEventArgs(ex)); }
    }

    public void Cancel()
    {
        lock (gate)
        {
            if (finished) return;
            cancellation.Cancel();
        }
        Stop();
    }
}
