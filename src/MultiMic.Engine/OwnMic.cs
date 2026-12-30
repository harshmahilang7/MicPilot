using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;

namespace MultiMic.Engine;

/// <summary>
/// The mute of "Microphone (MicPilot)" in Windows. When an app mutes its own recording there, newer
/// Windows versions mute the whole microphone, and it stays so after the app is gone: MicPilot hears
/// the user, but nobody else does.
/// </summary>
public sealed class OwnMic : IDisposable
{
    private readonly Lock _gate = new();
    private MMDevice? _device;
    private long _lookedAt = -60_000;

    /// <summary>Null when the microphone is not there.</summary>
    public bool? Muted
    {
        get
        {
            lock (_gate)
                try { return Find()?.AudioEndpointVolume.Mute; }
                catch (Exception ex) when (ex is COMException or InvalidCastException) { Forget(); return null; } // plugged out just now
        }
    }

    /// <summary>For when the user plainly wants to be heard.</summary>
    public void Unmute(string why)
    {
        lock (_gate)
            try
            {
                _lookedAt = -60_000;
                if (Find() is not { } device || !device.AudioEndpointVolume.Mute) return;
                device.AudioEndpointVolume.Mute = false;
                Log.Write($"Windows had muted the MicPilot microphone; opened ({why})");
            }
            catch (Exception ex) when (ex is COMException or InvalidCastException or UnauthorizedAccessException) { Forget(); Log.Write($"MicPilot microphone: {ex.Message}"); }
    }

    private MMDevice? Find()
    {
        if (_device is { State: DeviceState.Active }) return _device;
        Forget();
        if (Environment.TickCount64 - _lookedAt < 3000) return null;
        _lookedAt = Environment.TickCount64;
        using var all = new MMDeviceEnumerator();
        foreach (MMDevice device in all.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
            if (_device is null && device.FriendlyName.Contains("(MicPilot)", StringComparison.OrdinalIgnoreCase)) _device = device;
            else device.Dispose();
        return _device;
    }

    private void Forget() { _device?.Dispose(); _device = null; }

    public void Dispose() { lock (_gate) Forget(); }
}
