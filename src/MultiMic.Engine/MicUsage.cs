using System.Diagnostics;
using MultiMic.Core;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace MultiMic.Engine;

public sealed record MicUser(int ProcessId, string App, string Device, bool Muted, bool Active);

/// <summary>
/// Lists the apps that are recording right now, on every input including virtual ones.
/// Use from one thread. Devices and names are cached because reading them is slow.
/// </summary>
public sealed class MicUsage : IDisposable
{
    private const long DeviceRefreshMs = 10_000;

    private readonly List<(MMDevice Device, AudioSessionManager Sessions, string Name)> _devices = [];
    private readonly Dictionary<int, string> _names = [];
    private long _refreshAt;

    /// <summary>
    /// Blocks or allows one app. False when Windows would mute the mic for every app instead, as
    /// current versions do; then nothing is changed.
    /// </summary>
    public bool SetMuted(string app, bool muted)
    {
        bool alone = true;
        foreach (var (device, manager, _) in Devices(quick: false))
        {
            manager.RefreshSessions();
            SessionCollection sessions = manager.Sessions;
            for (int i = 0; i < sessions.Count; i++)
            {
                using AudioSessionControl session = sessions[i];
                if (session.State == AudioSessionState.AudioSessionStateExpired || !string.Equals(AppName((int)session.GetProcessID), app, StringComparison.OrdinalIgnoreCase)) continue;
                bool before = device.AudioEndpointVolume.Mute;
                session.SimpleAudioVolume.Mute = muted;
                if (!muted || before || !device.AudioEndpointVolume.Mute) continue;
                session.SimpleAudioVolume.Mute = alone = false;
            }
        }
        return alone;
    }

    /// <summary>The real mics, and which of them other apps have open, not through a virtual one.</summary>
    /// <param name="quick">Uses the devices known from before; listing them anew takes a second.</param>
    public (string[] Present, DirectMic[] Used) ReadDirect(bool quick = false)
    {
        var used = new HashSet<string>();
        ForEachSession((session, pid, name, device) =>
        {
            if (pid != 0 && !MicPolicy.IsVirtual(name) && !AppName(pid).StartsWith("MultiMic", StringComparison.OrdinalIgnoreCase)) used.Add(device.ID);
        }, quick);
        var real = _devices.Where(d => !MicPolicy.IsVirtual(d.Name)).ToList();
        return ([.. real.Select(d => d.Device.ID)], [.. real.Where(d => used.Contains(d.Device.ID)).Select(d => new DirectMic(d.Device.ID, d.Device.AudioEndpointVolume.Mute))]);
    }

    /// <summary>Mutes mics for every app, as the switch in the Windows sound settings does.</summary>
    public void SetMuted(IReadOnlyDictionary<string, bool> mics)
    {
        foreach (var (device, _, name) in _devices)
            if (mics.TryGetValue(device.ID, out bool mute))
            {
                device.AudioEndpointVolume.Mute = mute;
                Log.Write($"{(mute ? "Muted" : "Unmuted")} {MicPolicy.StableName(name)} for all apps");
            }
    }

    /// <summary>Apps recording from MultiMic now.</summary>
    public IReadOnlySet<string> ReadOurs(bool quick)
    {
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        ForEachSession((session, pid, device, _) =>
        {
            if (pid != 0 && device.Contains("MicPilot", StringComparison.OrdinalIgnoreCase) && session.State == AudioSessionState.AudioSessionStateActive
                && !AppName(pid).StartsWith("MultiMic", StringComparison.OrdinalIgnoreCase)) found.Add(AppName(pid));
        }, quick);
        return found;
    }

    /// <summary>Apps that are recording, plus apps muted here so they can be unmuted.</summary>
    public IReadOnlyList<MicUser> Read()
    {
        var users = new HashSet<MicUser>();
        ForEachSession((session, pid, device, _) =>
        {
            bool muted = session.SimpleAudioVolume.Mute;
            bool active = session.State == AudioSessionState.AudioSessionStateActive;
            if (muted || active) users.Add(new MicUser(pid, AppName(pid), device, muted, active));
        });
        return [.. users];
    }

    private List<(MMDevice Device, AudioSessionManager Sessions, string Name)> Devices(bool quick)
    {
        if (_refreshAt == 0 || !quick && Environment.TickCount64 >= _refreshAt) RefreshDevices();
        return _devices;
    }

    private void ForEachSession(Action<AudioSessionControl, int, string, MMDevice> action, bool quick = false)
    {
        Devices(quick);
        try
        {
            foreach (var (device, manager, name) in _devices)
            {
                manager.RefreshSessions();
                SessionCollection sessions = manager.Sessions;
                for (int i = 0; i < sessions.Count; i++)
                {
                    using AudioSessionControl session = sessions[i];
                    if (session.State == AudioSessionState.AudioSessionStateExpired) continue;
                    int pid = (int)session.GetProcessID;
                    if (pid != Environment.ProcessId) action(session, pid, name, device);
                }
            }
        }
        catch
        {
            _refreshAt = 0; // a device went away: list them again next time
            throw;
        }
    }

    private void RefreshDevices()
    {
        Clear();
        using var enumerator = new MMDeviceEnumerator();
        foreach (MMDevice device in enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
            _devices.Add((device, device.AudioSessionManager, device.FriendlyName));
        _refreshAt = Environment.TickCount64 + DeviceRefreshMs;
    }

    private string AppName(int pid)
    {
        if (_names.TryGetValue(pid, out string? known)) return known;
        try { using var p = Process.GetProcessById(pid); return _names[pid] = p.ProcessName; }
        catch { return $"process {pid}"; }
    }

    private void Clear()
    {
        foreach (var (device, _, _) in _devices) device.Dispose();
        _devices.Clear();
        _names.Clear(); // Windows reuses process ids
    }

    public void Dispose() => Clear();
}
