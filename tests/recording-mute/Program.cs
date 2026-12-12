using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using KoeType;
using NAudio.CoreAudioApi;
using NAudio.Wave;

// Checks for "mute other sounds while recording" (OutputMuteLease + DictationCapture).
// Fake outputs and a fake microphone cover the lifecycle; "-real" adds one short mute-and-restore on this PC's outputs.
internal static class Program
{
    private static int failures;

    private static int Main(string[] args)
    {
        Run("mutes unmuted outputs, leaves muted ones, restores exactly", MutesAndRestores);
        Run("own change notices are not mistaken for the user's", OwnNoticesIgnored);
        Run("user unmutes during recording: stays unmuted, not touched", UserUnmutes);
        Run("user unmutes then mutes again: stays muted", UserUnmutesThenMutes);
        Run("volume change while muted (other context): still restored", VolumeChangeRestored);
        Run("late notice of an earlier unmute: still restored", StaleNoticeRestored);
        Run("output that appears while recording is muted and restored", AppearingOutput);
        Run("output that appears after release is not touched", AppearsAfterRelease);
        Run("output unplugged and back while recording: restored through the new connection", UnpluggedAndBack);
        Run("output gone at release: reported, not claimed restored", GoneAtRelease);
        Run("output that refuses mute: reported, others still muted and restored", RefusesMute);
        Run("listing outputs fails: reported, nothing changed", ListingFails);
        Run("release waits for an output being muted right now", ReleaseWaitsForInFlight);
        Run("release twice unmutes once", ReleaseIdempotent);

        Run("capture: stop releases before RecordingEnded, once", CaptureStop);
        Run("capture: cancel releases before RecordingEnded, once", CaptureCancel);
        Run("capture: start failure releases and rethrows", CaptureStartFails);
        Run("microphone denied on start: tagged, muted outputs restored", AccessDeniedOnStart);
        Run("microphone revoked mid-recording: retain the partial result and cause", AccessRevoked);
        Run("privacy switched off without a driver error: don't insert a truncated sentence", SilentRevocation);
        Run("busy microphone, unplugged input and file errors don't open privacy settings", NotAccessDenied);
        Run("capture: microphone stops inside StartRecording", CaptureStopsDuringStart);
        Run("capture: microphone disconnected while recording", CaptureDisconnected);
        Run("capture: recognizer fails while still recording", CaptureRecognizerFails);
        Run("capture: StopRecording throws", CaptureStopThrows);
        Run("capture: without muting (previous constructor shape)", CaptureWithoutMute);

        if (args.Contains("-real", StringComparer.OrdinalIgnoreCase))
        {
            Run("real outputs: muted while held, restored exactly, microphones untouched", RealOutputs);
        }

        Console.WriteLine(failures == 0 ? "ALL PASSED" : $"{failures} FAILED");
        return failures == 0 ? 0 : 1;
    }

    private static void Run(string name, Action test)
    {
        try
        {
            test();
            Console.WriteLine("PASS  " + name);
        }
        catch (Exception ex)
        {
            failures++;
            Console.WriteLine("FAIL  " + name + "\n      " + ex.Message);
        }
    }

    private static void Check(bool condition, string what)
    {
        if (!condition) throw new Exception(what);
    }

    // ------------------------------------------------------------------ lease

    private static void MutesAndRestores()
    {
        var system = new FakeSystem();
        var speakers = system.Add("speakers");
        var headset = system.Add("headset", muted: true);
        var lease = OutputMuteLease.Acquire(system);
        Check(speakers.Muted && headset.Muted, "both muted while held");
        Check(lease.MutedCount == 1 && lease.Problem == null, "only the unmuted one is held, no problem");
        lease.Dispose();
        Check(!speakers.Muted, "speakers restored");
        Check(headset.Muted && headset.Changes == 0, "already-muted headset never touched");
        Check(system.Disposed && system.OpenHandles == 0, "everything released");
    }

    private static void OwnNoticesIgnored()
    {
        var system = new FakeSystem();
        var speakers = system.Add("speakers");
        var lease = OutputMuteLease.Acquire(system);
        speakers.SetByOther(false);
        speakers.Replay(); // the lease's own mute notice, delivered late: not a user re-mute
        speakers.Muted = true; // (as if that mute had landed after the user's unmute)
        lease.Dispose();
        Check(!speakers.Muted && speakers.Unmutes == 1, "restored once");
    }

    private static void UserUnmutes()
    {
        var system = new FakeSystem();
        var speakers = system.Add("speakers");
        var lease = OutputMuteLease.Acquire(system);
        speakers.SetByOther(false);
        int before = speakers.Changes;
        lease.Dispose();
        Check(!speakers.Muted && speakers.Changes == before, "user's unmute kept, no extra change");
    }

    private static void UserUnmutesThenMutes()
    {
        var system = new FakeSystem();
        var speakers = system.Add("speakers");
        var lease = OutputMuteLease.Acquire(system);
        speakers.SetByOther(false);
        speakers.SetByOther(true);
        lease.Dispose();
        Check(speakers.Muted, "user's later mute kept");
    }

    private static void VolumeChangeRestored()
    {
        var system = new FakeSystem();
        var speakers = system.Add("speakers");
        var lease = OutputMuteLease.Acquire(system);
        speakers.NoticeFromOther(true); // volume moved, still muted
        lease.Dispose();
        Check(!speakers.Muted, "restored");
    }

    private static void StaleNoticeRestored()
    {
        var system = new FakeSystem();
        var speakers = system.Add("speakers");
        var lease = OutputMuteLease.Acquire(system);
        speakers.NoticeFromOther(false); // an unmuted state reported after the lease's mute had applied
        lease.Dispose();
        Check(!speakers.Muted, "not left muted");
    }

    private static void AppearingOutput()
    {
        var system = new FakeSystem();
        var speakers = system.Add("speakers");
        var lease = OutputMuteLease.Acquire(system);
        var bluetooth = system.Add("bluetooth", active: false);
        system.Plug(bluetooth);
        Check(bluetooth.Muted, "new output muted");
        lease.Dispose();
        Check(!speakers.Muted && !bluetooth.Muted, "both restored");
    }

    private static void AppearsAfterRelease()
    {
        var system = new FakeSystem();
        system.Add("speakers");
        var lease = OutputMuteLease.Acquire(system);
        lease.Dispose();
        var late = system.Add("late", active: false);
        system.Plug(late);
        Check(!late.Muted && late.Changes == 0, "untouched");
    }

    private static void UnpluggedAndBack()
    {
        var system = new FakeSystem();
        var usb = system.Add("usb");
        var lease = OutputMuteLease.Acquire(system);
        system.Unplug(usb);
        system.Plug(usb); // Windows keeps the mute; the old connection is stale
        lease.Dispose();
        Check(!usb.Muted, "restored through the new connection");
        Check(lease.Problem == null, "no problem reported");
    }

    private static void GoneAtRelease()
    {
        var system = new FakeSystem();
        var usb = system.Add("usb");
        var lease = OutputMuteLease.Acquire(system);
        system.Unplug(usb);
        lease.Dispose();
        Check(lease.Problem == OutputMuteLease.RestoreFailed, "restore failure reported: " + lease.Problem);
        Check(usb.Muted, "(Windows keeps it muted; the notice says so)");
    }

    private static void RefusesMute()
    {
        var system = new FakeSystem();
        var speakers = system.Add("speakers");
        var hdmi = system.Add("hdmi");
        hdmi.FailMute = true;
        var lease = OutputMuteLease.Acquire(system);
        Check(speakers.Muted && !hdmi.Muted, "one muted, one not");
        Check(lease.Problem == OutputMuteLease.MuteFailed, "mute failure reported");
        lease.Dispose();
        Check(!speakers.Muted && !hdmi.Muted, "restored");
    }

    private static void ListingFails()
    {
        var system = new FakeSystem { FailListing = true };
        var speakers = system.Add("speakers");
        var lease = OutputMuteLease.Acquire(system);
        Check(lease.Problem == OutputMuteLease.MuteFailed && lease.MutedCount == 0 && !speakers.Muted, "reported, nothing muted");
        lease.Dispose();
        Check(system.Disposed, "released");
    }

    private static void ReleaseWaitsForInFlight()
    {
        var system = new FakeSystem();
        var lease = OutputMuteLease.Acquire(system);
        var slow = system.Add("slow", active: false);
        using var entered = new ManualResetEventSlim();
        using var proceed = new ManualResetEventSlim();
        slow.BeforeSet = () => { entered.Set(); proceed.Wait(); };
        var plug = Task.Run(() => system.Plug(slow));
        Check(entered.Wait(5000), "mute started");
        var release = Task.Run(lease.Dispose);
        Check(!release.Wait(200), "release waits");
        slow.BeforeSet = null;
        proceed.Set();
        Check(release.Wait(5000) && plug.Wait(5000), "both finish");
        Check(!slow.Muted, "not left muted");
    }

    private static void ReleaseIdempotent()
    {
        var system = new FakeSystem();
        var speakers = system.Add("speakers");
        var lease = OutputMuteLease.Acquire(system);
        Parallel.For(0, 8, _ => lease.Dispose());
        Check(!speakers.Muted && speakers.Unmutes == 1, "one unmute");
    }

    // ------------------------------------------------------------------ capture

    private static (FakeSystem System, FakeDevice Speakers, OutputMuteLease Lease) Muted()
    {
        var system = new FakeSystem();
        var speakers = system.Add("speakers");
        return (system, speakers, OutputMuteLease.Acquire(system));
    }

    /// <summary>The outputs' state at the moment RecordingEnded completes (synchronous continuation).</summary>
    private static Task<bool> MutedWhenEnded(DictationCapture capture, FakeDevice device)
    {
        return capture.RecordingEnded.ContinueWith(_ => device.Muted, TaskContinuationOptions.ExecuteSynchronously);
    }

    private static void Finish(DictationCapture capture)
    {
        try { capture.Completion.Wait(10000); }
        catch (AggregateException) { }
        Check(capture.Completion.IsCompleted, "worker finished");
    }

    private static void CaptureStop()
    {
        var (_, speakers, lease) = Muted();
        var mic = new FakeMicrophone();
        var capture = new DictationCapture(mic, (_, _) => "text", lease);
        var ended = MutedWhenEnded(capture, speakers);
        Check(speakers.Muted, "muted while recording");
        mic.Speak(TimeSpan.FromSeconds(1));
        capture.Stop();
        Check(ended.Wait(5000) && !ended.Result, "restored before RecordingEnded");
        Finish(capture);
        Check(capture.Completion.Result == "text" && speakers.Unmutes == 1 && capture.OutputMuteProblem == null, "result kept, one unmute");
    }

    private static void CaptureCancel()
    {
        var (_, speakers, lease) = Muted();
        var mic = new FakeMicrophone();
        using var recognizing = new ManualResetEventSlim();
        var capture = new DictationCapture(mic, (_, token) =>
        {
            recognizing.Set();
            token.WaitHandle.WaitOne(5000);
            token.ThrowIfCancellationRequested();
            return "late";
        }, lease);
        var ended = MutedWhenEnded(capture, speakers);
        mic.Speak(TimeSpan.FromSeconds(31)); // a long recording: recognition starts while still recording
        Check(recognizing.Wait(5000), "recognition running during recording");
        Check(speakers.Muted, "still muted while recording");
        capture.Cancel();
        Check(ended.Wait(5000) && !ended.Result, "restored before RecordingEnded");
        Finish(capture);
        Check(capture.Completion.IsCanceled || capture.Completion.IsFaulted, "cancelled");
        Check(speakers.Unmutes == 1, "one unmute");
    }

    private static void CaptureStartFails()
    {
        var (system, speakers, lease) = Muted();
        var mic = new FakeMicrophone { FailStart = true };
        try
        {
            _ = new DictationCapture(mic, (_, _) => "", lease);
            throw new Exception("constructor should throw");
        }
        catch (InvalidOperationException) { }
        Check(!speakers.Muted && speakers.Unmutes == 1 && system.Disposed && mic.Disposed, "restored and released");
    }

    private static void CaptureStopsDuringStart()
    {
        var (_, speakers, lease) = Muted();
        var mic = new FakeMicrophone { StopDuringStart = true };
        var capture = new DictationCapture(mic, (_, _) => "", lease);
        Check(capture.RecordingEnded.Wait(5000) && !speakers.Muted, "restored, ended");
        Finish(capture);
        Check(capture.Completion.IsFaulted && speakers.Unmutes == 1, "device error surfaces, one unmute");
    }

    private static void AccessDeniedOnStart()
    {
        var (_, speakers, lease) = Muted();
        var error = new COMException("privacy", unchecked((int)0x80070005));
        var mic = new FakeMicrophone { StartError = error };
        try
        {
            _ = new DictationCapture(mic, (_, _) => "", lease);
            throw new Exception("start should fail");
        }
        catch (MicrophoneAccessDeniedException ex)
        {
            Check(ex.InnerException == error && mic.Disposed && !speakers.Muted && speakers.Unmutes == 1, "release before permission recovery");
        }
    }

    private static void AccessRevoked()
    {
        var (_, speakers, lease) = Muted();
        var mic = new FakeMicrophone();
        var capture = new DictationCapture(mic, (_, _) => "already captured", lease);
        mic.Speak(TimeSpan.FromSeconds(1));
        mic.Disconnect(new UnauthorizedAccessException());
        Finish(capture);
        var failure = capture.Completion.Exception?.InnerException;
        Check(failure is PartialDictationException { PartialText: "already captured" } &&
            MicrophoneAccess.WasDenied(failure), "partial text with tagged mic failure");
        Check(!speakers.Muted && speakers.Unmutes == 1 && mic.Disposed, "mic and mute released");
    }

    private static void SilentRevocation()
    {
        var mic = new FakeMicrophone();
        bool denied = false;
        var capture = new DictationCapture(mic, (_, _) => "prefix", accessBlocked: () => denied);
        mic.Speak(TimeSpan.FromSeconds(1));
        denied = true;
        capture.Stop();
        Finish(capture);
        Check(capture.Completion.Exception?.InnerException is PartialDictationException { PartialText: "prefix" } &&
            MicrophoneAccess.WasDenied(capture.Completion.Exception), "incomplete speech kept for manual recovery");
    }

    private static void NotAccessDenied()
    {
        var busy = new COMException("in use", unchecked((int)0x8889000A));
        var mic = new FakeMicrophone { StartError = busy };
        try
        {
            _ = new DictationCapture(mic, (_, _) => "");
            throw new Exception("busy microphone should fail");
        }
        catch (COMException ex) when (ex == busy) { }

        mic = new FakeMicrophone();
        var capture = new DictationCapture(mic, (_, _) => "");
        mic.Disconnect(new COMException("disconnected", unchecked((int)0x88890004)));
        Finish(capture);
        Check(capture.Completion.IsFaulted && !MicrophoneAccess.WasDenied(capture.Completion.Exception), "device invalidated");

        mic = new FakeMicrophone();
        capture = new DictationCapture(mic, (_, _) => throw new UnauthorizedAccessException("model file"));
        mic.Speak(TimeSpan.FromSeconds(1));
        capture.Stop();
        Finish(capture);
        Check(capture.Completion.Exception?.InnerException is UnauthorizedAccessException &&
            !MicrophoneAccess.WasDenied(capture.Completion.Exception), "model access");
    }

    private static void CaptureDisconnected()
    {
        var (_, speakers, lease) = Muted();
        var mic = new FakeMicrophone();
        var capture = new DictationCapture(mic, (_, _) => "text", lease);
        var ended = MutedWhenEnded(capture, speakers);
        mic.Speak(TimeSpan.FromSeconds(1));
        mic.Disconnect();
        Check(ended.Wait(5000) && !ended.Result, "restored before RecordingEnded");
        Finish(capture);
        Check(capture.Completion.IsFaulted && speakers.Unmutes == 1, "disconnect reported, one unmute");
    }

    private static void CaptureRecognizerFails()
    {
        var (_, speakers, lease) = Muted();
        var mic = new FakeMicrophone();
        var capture = new DictationCapture(mic, (_, _) => throw new InvalidOperationException("engine"), lease);
        var ended = MutedWhenEnded(capture, speakers);
        mic.Speak(TimeSpan.FromSeconds(31));
        Check(ended.Wait(5000) && !ended.Result, "recording stopped and restored");
        Finish(capture);
        Check(capture.Completion.IsFaulted && speakers.Unmutes == 1, "failure surfaces, one unmute");
    }

    private static void CaptureStopThrows()
    {
        var (_, speakers, lease) = Muted();
        var mic = new FakeMicrophone { FailStop = true };
        var capture = new DictationCapture(mic, (_, _) => "", lease);
        capture.Stop();
        Check(capture.RecordingEnded.Wait(5000) && !speakers.Muted, "restored");
        Finish(capture);
        Check(speakers.Unmutes == 1, "one unmute");
    }

    private static void CaptureWithoutMute()
    {
        var mic = new FakeMicrophone();
        var capture = new DictationCapture(mic, (_, _) => "plain");
        mic.Speak(TimeSpan.FromSeconds(1));
        capture.Stop();
        Finish(capture);
        Check(capture.Completion.Result == "plain" && capture.OutputMuteProblem == null, "works as before");
    }

    // ------------------------------------------------------------------ real

    private static void RealOutputs()
    {
        // Runs on an MTA thread like DictationService. Restores the snapshot unless the user changed an output meanwhile.
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { RealOutputsOnMta(); }
            catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();
        thread.Join();
        if (error != null) throw error;
    }

    private static void RealOutputsOnMta()
    {
        using var devices = new MMDeviceEnumerator();
        Dictionary<string, (bool Muted, float Volume)> Snapshot(DataFlow flow)
        {
            var result = new Dictionary<string, (bool, float)>();
            foreach (var d in devices.EnumerateAudioEndPoints(flow, DeviceState.Active))
            {
                using (d) result[d.ID] = (d.AudioEndpointVolume.Mute, d.AudioEndpointVolume.MasterVolumeLevelScalar);
            }
            return result;
        }

        var outputs = Snapshot(DataFlow.Render);
        var inputs = Snapshot(DataFlow.Capture);
        Console.WriteLine($"      before: {outputs.Count} output(s) {Describe(outputs)}; {inputs.Count} input(s) {Describe(inputs)}");
        Check(outputs.Count > 0, "no active output to test");
        var notices = new List<(string Id, bool Muted, Guid Context)>();
        var watched = new List<MMDevice>();
        foreach (var d in devices.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
        {
            string id = d.ID;
            d.AudioEndpointVolume.OnVolumeNotification += n => { lock (notices) notices.Add((id, n.Muted, n.EventContext)); };
            watched.Add(d);
        }

        OutputMuteLease? lease = null;
        Dictionary<string, (bool Muted, float Volume)> held;
        try
        {
            lease = OutputMuteLease.AcquireSystem();
            Thread.Sleep(300);
            held = Snapshot(DataFlow.Render);
            Check(lease.Problem == null, "problem: " + lease.Problem);
        }
        finally
        {
            lease?.Dispose();
        }

        Thread.Sleep(300);
        var after = Snapshot(DataFlow.Render);
        var inputsAfter = Snapshot(DataFlow.Capture);
        foreach (var d in watched) d.Dispose();
        Console.WriteLine($"      held:   {Describe(held)}");
        Console.WriteLine($"      after:  {Describe(after)}; inputs {Describe(inputsAfter)}");
        List<(string Id, bool Muted, Guid Context)> seen;
        lock (notices) seen = notices.ToList();
        Console.WriteLine($"      notices: {string.Join(", ", seen.Select(n => (n.Muted ? "mute" : "unmute") + (n.Context == Guid.Empty ? " (no context)" : " (lease context)")))}");

        Check(held.All(o => o.Value.Muted), "every output muted while held");
        Check(after.Count == outputs.Count && after.All(o => outputs.TryGetValue(o.Key, out var b) && b == o.Value), "outputs exactly as before (mute and volume)");
        Check(inputsAfter.Count == inputs.Count && inputsAfter.All(i => inputs.TryGetValue(i.Key, out var b) && b == i.Value), "microphones untouched");
        Check(seen.Count > 0 && seen.All(n => n.Context != Guid.Empty) && seen.Select(n => n.Context).Distinct().Count() == 1,
            "Windows reported the lease's own changes with its event context");
    }

    private static string Describe(Dictionary<string, (bool Muted, float Volume)> state) =>
        string.Join(" ", state.Values.Select(s => (s.Muted ? "muted" : "on") + $"@{s.Volume:P0}"));

    // ------------------------------------------------------------------ fakes

    private sealed class FakeDevice(FakeSystem system, string id)
    {
        public string Id { get; } = id;
        public bool Muted { get; set; }
        public bool Active { get; set; } = true;
        public bool FailMute { get; set; }
        public int Changes { get; set; }
        public int Unmutes { get; set; }
        public Action? BeforeSet { get; set; }
        public int Generation { get; set; }
        public List<FakeHandle> Handles { get; } = new();
        public (bool Muted, Guid Context) Last { get; set; }

        public void Raise(bool muted, Guid context)
        {
            FakeHandle[] live;
            lock (system) live = Handles.Where(h => !h.Disposed && h.Generation == Generation).ToArray();
            foreach (var h in live) h.Raise(muted, context);
        }

        /// <summary>The user or another app sets the switch (no event context).</summary>
        public void SetByOther(bool muted)
        {
            Muted = muted;
            Changes++;
            Raise(muted, Guid.Empty);
        }

        /// <summary>A notice from someone else that doesn't change the switch now (a volume move, or a late notice).</summary>
        public void NoticeFromOther(bool muted) => Raise(muted, Guid.Empty);

        public void Replay() => Raise(Last.Muted, Last.Context);
    }

    private sealed class FakeHandle(FakeDevice device) : IOutputEndpoint
    {
        public int Generation { get; } = device.Generation;
        public bool Disposed { get; private set; }
        public string Id => device.Id;
        public event Action<bool, Guid>? Changed;

        private void Live()
        {
            if (Disposed) throw new ObjectDisposedException(Id);
            if (!device.Active || Generation != device.Generation) throw new COMException("device invalidated", unchecked((int)0x88890004));
        }

        public bool Muted
        {
            get
            {
                Live();
                return device.Muted;
            }
        }

        public void SetMuted(bool muted, Guid context)
        {
            Live();
            device.BeforeSet?.Invoke();
            if (muted && device.FailMute) throw new COMException("refused", unchecked((int)0x80070005));
            device.Muted = muted;
            device.Changes++;
            if (!muted) device.Unmutes++;
            device.Last = (muted, context);
            device.Raise(muted, context);
        }

        public void Raise(bool muted, Guid context) => Changed?.Invoke(muted, context);

        public void Dispose() => Disposed = true;
    }

    private sealed class FakeSystem : IOutputEndpoints
    {
        private readonly List<FakeDevice> devices = new();
        public bool FailListing { get; set; }
        public bool Disposed { get; private set; }
        public event Action<string>? Activated;

        public int OpenHandles
        {
            get
            {
                lock (this) return devices.Sum(d => d.Handles.Count(h => !h.Disposed));
            }
        }

        public FakeDevice Add(string id, bool muted = false, bool active = true)
        {
            var device = new FakeDevice(this, id) { Muted = muted, Active = active };
            lock (this) devices.Add(device);
            return device;
        }

        private FakeHandle Handle(FakeDevice device)
        {
            var handle = new FakeHandle(device);
            lock (this) device.Handles.Add(handle);
            return handle;
        }

        public IReadOnlyList<IOutputEndpoint> OpenActive()
        {
            if (FailListing) throw new COMException("listing", unchecked((int)0x80004005));
            FakeDevice[] active;
            lock (this) active = devices.Where(d => d.Active).ToArray();
            return active.Select(Handle).ToArray();
        }

        public IOutputEndpoint? Open(string id)
        {
            FakeDevice? device;
            lock (this) device = devices.FirstOrDefault(d => d.Id == id && d.Active);
            return device == null ? null : Handle(device);
        }

        /// <summary>The output becomes active; delivered like Core Audio (the lease's handler runs on the caller here).</summary>
        public void Plug(FakeDevice device)
        {
            device.Active = true;
            Activated?.Invoke(device.Id);
        }

        public void Unplug(FakeDevice device)
        {
            device.Active = false;
            device.Generation++;
        }

        public void Dispose() => Disposed = true;
    }

    private sealed class FakeMicrophone : IWaveIn
    {
        public WaveFormat WaveFormat { get; set; } = new WaveFormat(16000, 16, 1);
        public bool FailStart { get; set; }
        public Exception? StartError { get; set; }
        public bool FailStop { get; set; }
        public bool StopDuringStart { get; set; }
        public bool Disposed { get; private set; }
        public event EventHandler<WaveInEventArgs>? DataAvailable;
        public event EventHandler<StoppedEventArgs>? RecordingStopped;

        public void StartRecording()
        {
            if (StartError != null) throw StartError;
            if (FailStart) throw new InvalidOperationException("start");
            if (StopDuringStart) RecordingStopped?.Invoke(this, new StoppedEventArgs(new IOException("lost at start")));
        }

        public void StopRecording()
        {
            if (FailStop) throw new COMException("stop", unchecked((int)0x88890004));
            // NAudio raises RecordingStopped from its capture thread.
            Task.Run(() => RecordingStopped?.Invoke(this, new StoppedEventArgs()));
        }

        /// <summary>A tone, in 40 ms packets like the real capture.</summary>
        public void Speak(TimeSpan length)
        {
            byte[] packet = new byte[1280];
            for (int i = 0; i < packet.Length / 2; i++)
            {
                short s = (short)(8000 * Math.Sin(i / 4.0));
                packet[2 * i] = (byte)s;
                packet[2 * i + 1] = (byte)(s >> 8);
            }

            for (long sent = 0; sent < length.TotalSeconds * 32000; sent += packet.Length)
            {
                DataAvailable?.Invoke(this, new WaveInEventArgs(packet, packet.Length));
            }
        }

        public void Disconnect(Exception? cause = null) => Task.Run(() => RecordingStopped?.Invoke(this, new StoppedEventArgs(cause)));

        public void Dispose() => Disposed = true;
    }
}
