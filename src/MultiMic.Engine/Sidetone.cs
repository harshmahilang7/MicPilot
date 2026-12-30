using System.Runtime.InteropServices;
using MultiMic.Core;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace MultiMic.Engine;

/// <summary>
/// Plays the user's outgoing voice in their own headphones. Never through speakers: the mic would
/// pick it up again and howl. Holds no device while off.
/// </summary>
public sealed class Sidetone : IDisposable
{
    private static readonly PropertyKey FormFactor = new(new Guid("1da5d803-d492-4edd-8c23-e0c0ffee7f0e"), 0);
    private const uint Headphones = 3, Headset = 5;

    private readonly Lock _gate = new();
    private readonly AutoResetEvent _wake = new(false);
    private volatile MicBuffer? _buffer;
    private volatile bool _on, _stop;
    private volatile float _volume = 0.5f;
    private Thread? _thread;

    /// <summary>The headphones in use, or null when off or when there are none.</summary>
    public string? Device { get; private set; }
    /// <summary>Interruptions since playing began.</summary>
    public (int Starved, int Skipped) Breaks => _buffer is { } b ? (b.Starved, b.Skipped) : default;
    public float Volume { set => _volume = Math.Clamp(value, 0, 1); }

    public bool On
    {
        get => _on;
        set
        {
            lock (_gate)
            {
                if (_on == value || _stop) return;
                _on = value;
                _wake.Set();
                if (value && _thread is not { IsAlive: true })
                {
                    _thread = new Thread(Work) { IsBackground = true, Name = "Hear my voice" };
                    _thread.Start();
                }
            }
        }
    }

    public void Push(ReadOnlySpan<float> frame) => _buffer?.Write(frame);

    /// <summary>The default output if it is worn on the head, else any other headphones.</summary>
    public static MMDevice? FindHeadphones(MMDeviceEnumerator devices)
    {
        MMDevice? found = null;
        string? preferred = null;
        if (devices.HasDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia))
            using (MMDevice d = devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia)) preferred = d.ID;
        foreach (MMDevice device in devices.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
        {
            if (IsWorn(device) && (found is null || device.ID == preferred)) { found?.Dispose(); found = device; }
            else device.Dispose();
        }
        return found;
    }

    public static bool IsWorn(MMDevice device)
    {
        try
        {
            if (device.Properties.Contains(FormFactor) && Convert.ToUInt32(device.Properties[FormFactor].Value) is Headphones or Headset) return true;
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or FormatException) { }
        return device.FriendlyName.Contains("headphone", StringComparison.OrdinalIgnoreCase)
            || device.FriendlyName.Contains("headset", StringComparison.OrdinalIgnoreCase)
            || device.FriendlyName.Contains("earphone", StringComparison.OrdinalIgnoreCase);
    }

    private void Work()
    {
        while (_on && !_stop)
        {
            try { PlayUntilChanged(); }
            catch (Exception ex) { Log.Write($"Hear my voice: {ex.Message}"); }
            _buffer = null;
            Device = null;
            if (_on && !_stop) _wake.WaitOne(1000);
        }
    }

    private void PlayUntilChanged()
    {
        using var devices = new MMDeviceEnumerator();
        using MMDevice? device = FindHeadphones(devices);
        if (device is null) return;
        var buffer = new MicBuffer();
        bool ended = false;
        using var player = new WasapiOut(device, AudioClientShareMode.Shared, useEventSync: true, latency: 20);
        player.PlaybackStopped += (_, _) => { ended = true; _wake.Set(); };
        player.Init(new Source(buffer, this));
        player.Play();
        _buffer = buffer;
        Device = device.FriendlyName;
        Log.Write($"Hear my voice through {device.FriendlyName}");
        string id = device.ID;
        while (_on && !_stop && !ended)
        {
            _wake.WaitOne(3000);
            using MMDevice? now = FindHeadphones(devices);
            if (now?.ID != id) break; // plugged or unplugged
        }
    }

    private sealed class Source(MicBuffer buffer, Sidetone owner) : IWaveProvider
    {
        private readonly float[] _frame = new float[AudioFormat.FrameSamples];
        private int _left;
        private float _gain;
        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(AudioFormat.SampleRate, 2);

        public int Read(byte[] bytes, int offset, int count)
        {
            Span<float> output = MemoryMarshal.Cast<byte, float>(bytes.AsSpan(offset, count));
            for (int i = 0; i + 1 < output.Length; i += 2)
            {
                if (_left == 0) { buffer.Read(_frame); _left = _frame.Length; }
                _gain += (owner._volume - _gain) * 0.002f;
                output[i] = output[i + 1] = _frame[^_left--] * _gain;
            }
            return count;
        }
    }

    public void Dispose()
    {
        lock (_gate) { _stop = true; _on = false; }
        _wake.Set();
        _thread?.Join(2000);
    }
}
