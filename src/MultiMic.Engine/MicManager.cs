using MultiMic.Core;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace MultiMic.Engine;

/// <summary>
/// Keeps one capture open per physical mic. Windows notifications only wake the worker;
/// all device work happens on that one thread, which also retries anything that failed.
/// Never changes the default device or any mute state.
/// </summary>
public sealed class MicManager : IMMNotificationClient, IDisposable
{
    private static readonly PropertyKey EnumeratorKey = new(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 24);
    private static readonly TimeSpan CheckInterval = TimeSpan.FromMilliseconds(500);
    private const long FullScanMs = 30_000; // safety net in case a Windows notification is missed

    private readonly AutoResetEvent _wake = new(false);
    private readonly Thread _worker;
    private volatile string[] _ignored;
    private volatile bool _useBluetooth, _needed = true;
    private volatile string? _wornId;
    private readonly Dictionary<string, MicCapture> _open = [];
    private readonly Dictionary<string, long> _retryAt = [];
    private readonly HashSet<string> _reported = [];
    private volatile IReadOnlyList<MicCapture> _mics = [];
    private volatile MicInfo[] _all = [];
    private volatile bool _stop;

    public MicManager(bool useBluetooth, string[]? ignored = null)
    {
        _ignored = ignored ?? [];
        _useBluetooth = useBluetooth;
        _worker = new Thread(Work) { IsBackground = true, Name = "Mic manager" };
        _worker.SetApartmentState(ApartmentState.MTA);
        _worker.Start();
    }

    /// <summary>Open mics, most preferred first.</summary>
    public IReadOnlyList<MicCapture> Mics => _mics;

    /// <summary>Every real mic Windows knows and that is connected, also those not in use.</summary>
    public MicInfo[] All => _all;

    /// <summary>The mic of the headphones that are the Windows default output, if any.</summary>
    public string? WornId => _wornId;

    /// <summary>
    /// False while no app records. Every mic is then closed: Windows shows none in use, and an open
    /// Bluetooth mic would make everything played in the headset sound like a phone call.
    /// </summary>
    public bool Needed
    {
        get => _needed;
        set
        {
            if (_needed == value) return;
            _needed = value;
            // At once, without looking for devices first: someone may be speaking already.
            if (value) Parallel.ForEach(_mics, m => { lock (m) m.Resume(); });
            _wake.Set();
        }
    }

    /// <summary>The Bluetooth mics, by name.</summary>
    public IReadOnlySet<string> Bluetooth => _bluetooth;
    private volatile HashSet<string> _bluetooth = [];

    /// <summary>Names of mics that are never opened.</summary>
    public string[] Ignored { set { _ignored = value; _wake.Set(); } }

    public bool UseBluetooth
    {
        get => _useBluetooth;
        set { if (_useBluetooth != value) { _useBluetooth = value; _wake.Set(); } }
    }

    private void Work()
    {
        MMDeviceEnumerator? enumerator = null;
        bool scan = true;
        long nextScan = 0;
        while (!_stop)
        {
            // Listing devices is expensive, so only do it when something may have changed.
            long now = Environment.TickCount64;
            if (!scan && now < nextScan && !_open.Values.Any(m => m.NeedsReopen) && !_retryAt.Values.Any(at => now >= at))
            {
                scan = _wake.WaitOne(CheckInterval);
                continue;
            }
            try
            {
                if (enumerator is null)
                {
                    enumerator = new MMDeviceEnumerator();
                    enumerator.RegisterEndpointNotificationCallback(this);
                }
                Reconcile(enumerator);
                nextScan = now + FullScanMs;
            }
            catch (Exception ex)
            {
                // For example the Windows audio service restarting. Start again from scratch.
                Log.Write($"Audio system unavailable, retrying: {ex.Message}");
                Release(ref enumerator);
                nextScan = 0;
            }
            scan = _wake.WaitOne(CheckInterval);
        }
        Release(ref enumerator);
        foreach (MicCapture mic in _open.Values) mic.Dispose();
        _open.Clear();
        _mics = [];
    }

    private void Release(ref MMDeviceEnumerator? enumerator)
    {
        if (enumerator is null) return;
        try { enumerator.UnregisterEndpointNotificationCallback(this); } catch { /* service is gone */ }
        try { enumerator.Dispose(); } catch { /* service is gone */ }
        enumerator = null;
    }

    private void Reconcile(MMDeviceEnumerator enumerator)
    {
        var present = new HashSet<string>();
        var order = new Dictionary<string, int>();
        var all = new List<(MicInfo Mic, int Order)>();
        bool changed = false;
        var wireless = new HashSet<string>();
        string? output = DefaultHeadphones(enumerator), worn = null;

        foreach (MMDevice device in enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active | DeviceState.Disabled))
        {
            bool keep = false;
            string id = "", name = "";
            try
            {
                id = device.ID;
                name = device.FriendlyName;
                bool bluetooth = MicPolicy.IsBluetooth(ReadEnumerator(device));
                if (MicPolicy.IsVirtual(name)) continue;
                int rank = MicPolicy.DefaultOrder(name, bluetooth);
                MicUse use = device.State == DeviceState.Disabled ? MicUse.DisabledInWindows
                    : _ignored.Contains(MicPolicy.StableName(name)) ? MicUse.Ignored
                    : bluetooth && !_useBluetooth ? MicUse.BluetoothOff
                    : !_needed ? MicUse.Ready : MicUse.Used;
                if (bluetooth) wireless.Add(MicPolicy.StableName(name));
                all.Add((new MicInfo(id, MicPolicy.StableName(name), use), rank));
                // Mics with a wire stay prepared, only stopped. A Bluetooth mic is closed for good: even
                // a stopped one could keep the headset in phone quality.
                if (use == MicUse.Ready && !bluetooth && _open.TryGetValue(id, out MicCapture? resting) && !resting.NeedsReopen)
                {
                    lock (resting) if (!_needed) resting.Pause();
                    if (output is not null && MicPolicy.SameDevice(name, output)) worn = id;
                    present.Add(id);
                    order[id] = rank;
                    continue;
                }
                if (use != MicUse.Used && !(use == MicUse.Ready && !bluetooth))
                {
                    if (use != MicUse.Ready && _reported.Add($"{id}{use}")) Log.Write($"Not using {name}: {use}");
                    continue;
                }

                if (output is not null && MicPolicy.SameDevice(name, output)) worn = id;
                present.Add(id);
                order[id] = rank;
                if (_open.TryGetValue(id, out MicCapture? existing))
                {
                    if (!existing.NeedsReopen)
                    {
                        lock (existing) if (_needed) existing.Resume();
                        continue;
                    }
                    Log.Write($"Reopening {name}: {existing.StopReason?.Message ?? "no audio arriving"}");
                    existing.Dispose();
                    _open.Remove(id);
                    changed = true;
                }
                if (_retryAt.TryGetValue(id, out long at) && Environment.TickCount64 < at) continue;

                _open[id] = new MicCapture(device, id, name);
                if (!_needed) _open[id].Pause(); // only prepared
                _retryAt.Remove(id);
                keep = changed = true;
                Log.Write($"Opened {name}");
            }
            catch (Exception ex)
            {
                _retryAt[id] = Environment.TickCount64 + 2000;
                Log.Write($"Cannot open {name}: {ex.Message}");
            }
            finally
            {
                if (!keep) device.Dispose();
            }
        }

        foreach (string id in _open.Keys.Where(id => !present.Contains(id)).ToList())
        {
            Log.Write($"Removed {_open[id].Name}");
            _open[id].Dispose();
            _open.Remove(id);
            changed = true;
        }

        foreach (string id in _retryAt.Keys.Where(id => !present.Contains(id)).ToList()) _retryAt.Remove(id);

        _wornId = worn;
        _bluetooth = wireless;
        MicInfo[] list = [.. all.OrderBy(m => m.Mic.Use == MicUse.DisabledInWindows).ThenBy(m => m.Order).ThenBy(m => m.Mic.Name)
            .Select(m => m.Mic.Use == MicUse.Used && !_open.ContainsKey(m.Mic.Id) ? m.Mic with { Use = MicUse.Unavailable } : m.Mic)];
        if (!list.SequenceEqual(_all)) _all = list;

        if (changed)
            _mics = [.. _open.Values.OrderBy(m => order[m.Id]).ThenBy(m => MicPolicy.StableName(m.Name))];
    }

    /// <summary>Name of the default output when it is worn on the head.</summary>
    private static string? DefaultHeadphones(MMDeviceEnumerator enumerator)
    {
        try
        {
            if (!enumerator.HasDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia)) return null;
            using MMDevice output = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            return Sidetone.IsWorn(output) ? output.FriendlyName : null;
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException) { return null; }
    }

    private static string ReadEnumerator(MMDevice device)
    {
        try { return device.Properties.Contains(EnumeratorKey) ? device.Properties[EnumeratorKey].Value as string ?? "" : ""; }
        catch { return ""; }
    }

    // Called on a Windows thread, which must not be blocked.
    public void OnDeviceStateChanged(string deviceId, DeviceState newState) => _wake.Set();
    public void OnDeviceAdded(string pwstrDeviceId) => _wake.Set();
    public void OnDeviceRemoved(string deviceId) => _wake.Set();
    public void OnDefaultDeviceChanged(DataFlow flow, Role role, string defaultDeviceId) => _wake.Set();
    public void OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key) { }

    public void Dispose()
    {
        _stop = true;
        _wake.Set();
        _worker.Join(5000);
    }
}
