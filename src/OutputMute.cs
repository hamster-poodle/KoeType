using System;
using System.Collections.Generic;
using System.Threading;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace KoeType;

/// <summary>One audio output (render endpoint) whose mute switch can be read and set.</summary>
internal interface IOutputEndpoint : IDisposable
{
    string Id { get; }

    bool Muted { get; }

    /// <summary>Sets the mute switch; the change notification carries <paramref name="context"/>.</summary>
    void SetMuted(bool muted, Guid context);

    /// <summary>Every volume or mute change, by anyone: the mute state after it and the changer's event context.</summary>
    event Action<bool, Guid>? Changed;
}

/// <summary>The active audio outputs, and outputs that become active later.</summary>
internal interface IOutputEndpoints : IDisposable
{
    IReadOnlyList<IOutputEndpoint> OpenActive();

    /// <summary>The output if it exists and is active now; otherwise null.</summary>
    IOutputEndpoint? Open(string id);

    /// <summary>An output became active (raised off the notifying thread).</summary>
    event Action<string>? Activated;
}

/// <summary>
/// Mutes the other sounds while one recording runs: every active output that is not muted already, including outputs
/// that become active meanwhile. The microphone is never touched and volume levels are never changed.
/// <see cref="Dispose"/> unmutes the outputs this lease muted, unless the user unmuted and then muted one again during
/// the recording (that choice is kept). The lease's own changes are told apart by the event context Windows reports.
/// </summary>
internal sealed class OutputMuteLease : IDisposable
{
    internal const string MuteFailed = "ミュートできなかった音声出力があります。";
    internal const string RestoreFailed = "ミュートを元に戻せなかった音声出力があります。Windows のサウンド設定を確認してください。";

    private readonly object gate = new();
    private readonly IOutputEndpoints outputs;
    private readonly Guid context = Guid.NewGuid();
    // Outputs this lease muted, and every output already looked at (including ones muted before the recording).
    private readonly Dictionary<string, Held> held = new(StringComparer.Ordinal);
    private readonly HashSet<string> seen = new(StringComparer.Ordinal);
    private readonly List<IOutputEndpoint> opened = new();
    private int adopting;
    private bool released;
    private bool muteFailed;
    private bool restoreFailed;

    private OutputMuteLease(IOutputEndpoints outputs)
    {
        this.outputs = outputs;
    }

    /// <summary>Where failures are logged (the desktop log in the app).</summary>
    internal static Action<string, Exception> Log { get; set; } = (_, _) => { };

    /// <summary>Mutes the active outputs. An output that can't be muted is reported by <see cref="Problem"/>, not thrown.</summary>
    public static OutputMuteLease Acquire(IOutputEndpoints outputs)
    {
        OutputMuteLease lease = new(outputs);
        try
        {
            // Subscribed first, so an output that appears during the enumeration is not missed.
            outputs.Activated += lease.OnActivated;
            IReadOnlyList<IOutputEndpoint> active;
            try
            {
                active = outputs.OpenActive();
            }
            catch (Exception ex)
            {
                lease.Fail("音声出力の一覧", ex);
                return lease;
            }

            foreach (IOutputEndpoint endpoint in active)
            {
                lease.Adopt(endpoint);
            }

            return lease;
        }
        catch
        {
            lease.Dispose();
            throw;
        }
    }

    /// <summary>The same for the system's outputs. Call on an MTA thread. Never throws.</summary>
    public static OutputMuteLease AcquireSystem()
    {
        try
        {
            return Acquire(new CoreAudioOutputs());
        }
        catch (Exception ex)
        {
            OutputMuteLease failed = new(new NoOutputs());
            failed.Fail("音声出力の準備", ex);
            return failed;
        }
    }

    /// <summary>How many outputs this lease has muted (and will unmute when released).</summary>
    public int MutedCount
    {
        get
        {
            lock (gate) return held.Count;
        }
    }

    /// <summary>A notice (Japanese source form) when an output couldn't be muted or unmuted; null when all went well.</summary>
    public string? Problem
    {
        get
        {
            lock (gate)
            {
                if (restoreFailed) return muteFailed ? MuteFailed + RestoreFailed : RestoreFailed;
                return muteFailed ? MuteFailed : null;
            }
        }
    }

    private void OnActivated(string id)
    {
        lock (gate)
        {
            if (released) return;
        }

        IOutputEndpoint? endpoint;
        try
        {
            endpoint = outputs.Open(id);
        }
        catch (Exception ex)
        {
            Fail("追加された音声出力", ex);
            return;
        }

        if (endpoint != null)
        {
            Adopt(endpoint);
        }
    }

    private void Adopt(IOutputEndpoint endpoint)
    {
        string id;
        Held? entry;
        lock (gate)
        {
            if (released)
            {
                DisposeQuietly(endpoint);
                return;
            }

            opened.Add(endpoint);
            id = endpoint.Id;
            // A muted output that was unplugged and came back keeps its entry; any other output is looked at once.
            if (!held.TryGetValue(id, out entry) && !seen.Add(id)) return;
            adopting++;
        }

        try
        {
            endpoint.Changed += (muted, changer) => OnChanged(id, muted, changer);
            bool muted = endpoint.Muted;
            lock (gate)
            {
                if (entry != null)
                {
                    entry.Endpoint = endpoint;
                    if (muted || entry.UserUnmuted) return;
                }
                else if (muted)
                {
                    // Muted before this recording: never touched, so never unmuted.
                    return;
                }
                else
                {
                    // Recorded before the change, so a failed or partial change is still undone on release.
                    held[id] = new Held(endpoint);
                }
            }

            endpoint.SetMuted(true, context);
        }
        catch (Exception ex)
        {
            Fail("音声出力のミュート", ex);
        }
        finally
        {
            lock (gate)
            {
                adopting--;
                Monitor.PulseAll(gate);
            }
        }
    }

    private void OnChanged(string id, bool muted, Guid changer)
    {
        if (changer == context) return;
        lock (gate)
        {
            if (released || !held.TryGetValue(id, out Held? entry)) return;
            entry.UserUnmuted |= !muted;
            entry.LastOther = muted;
        }
    }

    private void Fail(string what, Exception ex)
    {
        lock (gate) muteFailed = true;
        Log(what, ex);
    }

    /// <summary>Unmutes what this lease muted. Safe to call more than once and from any thread; never throws.</summary>
    public void Dispose()
    {
        lock (gate)
        {
            if (released) return;
            released = true;
        }

        try { outputs.Activated -= OnActivated; }
        catch (Exception ex) { Log("音声出力の通知の解除", ex); }

        List<KeyValuePair<string, Held>> restore;
        List<IOutputEndpoint> close;
        lock (gate)
        {
            // An output being muted right now must finish first, or it would stay muted.
            while (adopting > 0) Monitor.Wait(gate);
            restore = new List<KeyValuePair<string, Held>>(held);
            close = new List<IOutputEndpoint>(opened);
            opened.Clear();
        }

        foreach ((string id, Held entry) in restore)
        {
            // The user unmuted it and then muted it again: that is their choice now. Any other other-party change
            // (a volume change, an unmute, or a notice that arrived late) leaves it to end up unmuted as it was.
            if (entry.UserUnmuted && entry.LastOther == true) continue;
            if (TryUnmute(entry.Endpoint)) continue;

            // The connection may have gone stale (unplugged and back); try the output as it is now.
            IOutputEndpoint? current = null;
            try
            {
                current = outputs.Open(id);
                if (current == null || !TryUnmute(current))
                {
                    lock (gate) restoreFailed = true;
                }
            }
            catch (Exception ex)
            {
                lock (gate) restoreFailed = true;
                Log("音声出力のミュート解除", ex);
            }
            finally
            {
                if (current != null) DisposeQuietly(current);
            }
        }

        foreach (IOutputEndpoint endpoint in close) DisposeQuietly(endpoint);
        DisposeQuietly(outputs);
    }

    private bool TryUnmute(IOutputEndpoint endpoint)
    {
        try
        {
            // Read first: already unmuted (by the user, or a mute that never applied) stays as it is.
            if (endpoint.Muted) endpoint.SetMuted(false, context);
            return true;
        }
        catch (Exception ex)
        {
            Log("音声出力のミュート解除", ex);
            return false;
        }
    }

    private static void DisposeQuietly(IDisposable item)
    {
        try { item.Dispose(); }
        catch (Exception ex) { Log("音声出力の解放", ex); }
    }

    private sealed class Held(IOutputEndpoint endpoint)
    {
        public IOutputEndpoint Endpoint { get; set; } = endpoint;

        /// <summary>Someone else unmuted it during the recording.</summary>
        public bool UserUnmuted { get; set; }

        /// <summary>The mute state after the latest change by someone else, if any.</summary>
        public bool? LastOther { get; set; }
    }

    private sealed class NoOutputs : IOutputEndpoints
    {
        public event Action<string>? Activated { add { } remove { } }

        public IReadOnlyList<IOutputEndpoint> OpenActive() => Array.Empty<IOutputEndpoint>();

        public IOutputEndpoint? Open(string id) => null;

        public void Dispose()
        {
        }
    }
}

/// <summary>Windows Core Audio render endpoints. Create and use on an MTA thread.</summary>
internal sealed class CoreAudioOutputs : IOutputEndpoints, IMMNotificationClient
{
    private readonly MMDeviceEnumerator devices = new();
    private int registered;

    public CoreAudioOutputs()
    {
        devices.RegisterEndpointNotificationCallback(this);
        registered = 1;
    }

    public event Action<string>? Activated;

    public IReadOnlyList<IOutputEndpoint> OpenActive()
    {
        List<IOutputEndpoint> result = new();
        foreach (MMDevice device in devices.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
        {
            result.Add(new Endpoint(device));
        }

        return result;
    }

    public IOutputEndpoint? Open(string id)
    {
        MMDevice device;
        try
        {
            device = devices.GetDevice(id);
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            return null;
        }

        if (device.DataFlow != DataFlow.Render || device.State != DeviceState.Active)
        {
            device.Dispose();
            return null;
        }

        return new Endpoint(device);
    }

    // Core Audio callbacks must return quickly and must not call back into Core Audio: hand off to the pool.
    void IMMNotificationClient.OnDeviceStateChanged(string deviceId, DeviceState newState)
    {
        if (newState == DeviceState.Active && Activated is { } handler)
        {
            ThreadPool.QueueUserWorkItem(_ => handler(deviceId));
        }
    }

    void IMMNotificationClient.OnDeviceAdded(string pwstrDeviceId)
    {
    }

    void IMMNotificationClient.OnDeviceRemoved(string deviceId)
    {
    }

    void IMMNotificationClient.OnDefaultDeviceChanged(DataFlow flow, Role role, string defaultDeviceId)
    {
    }

    void IMMNotificationClient.OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key)
    {
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref registered, 0) == 1)
        {
            devices.UnregisterEndpointNotificationCallback(this);
        }

        devices.Dispose();
    }

    private sealed class Endpoint : IOutputEndpoint
    {
        private readonly MMDevice device;
        private readonly AudioEndpointVolume volume;

        public Endpoint(MMDevice device)
        {
            this.device = device;
            try
            {
                Id = device.ID;
                volume = device.AudioEndpointVolume;
            }
            catch
            {
                device.Dispose();
                throw;
            }

            volume.OnVolumeNotification += data =>
            {
                try { Changed?.Invoke(data.Muted, data.EventContext); }
                catch (Exception) { }
            };
        }

        public string Id { get; }

        public bool Muted => volume.Mute;

        public event Action<bool, Guid>? Changed;

        public void SetMuted(bool muted, Guid context)
        {
            // NAudio passes NotificationGuid as the event context of the change.
            volume.NotificationGuid = context;
            volume.Mute = muted;
        }

        public void Dispose() => device.Dispose();
    }
}
