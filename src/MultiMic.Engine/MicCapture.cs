using System.Runtime.InteropServices;
using MultiMic.Core;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace MultiMic.Engine;

/// <summary>Captures one endpoint as 48 kHz mono and keeps its latest analysis.</summary>
public sealed class MicCapture : IMicSource, IDisposable
{
    private const long StallMs = 1000;

    private readonly MMDevice _device;
    private readonly WasapiCapture _capture;
    private readonly WebRtcVoiceDetector _detector = new();
    private readonly MicAnalyzer _analyzer;
    private readonly float[] _frame = new float[AudioFormat.FrameSamples];
    private readonly Lock _gate = new();
    private readonly EchoCanceller _echo = new();
    private readonly float[] _reference = new float[AudioFormat.FrameSamples];
    private PlayedSound? _heardIn;
    private PlayedSound.Reader? _played;
    private static readonly FrameStats Silent = new(MicAnalyzer.SilenceDb, MicAnalyzer.SilenceDb, false, false);
    private FrameStats _stats = Silent;
    private int _filled;
    private long _lastDataTick = Environment.TickCount64;
    private long _frames;
    private volatile bool _stopped, _paused;
    private bool _disposed;

    public MicCapture(MMDevice device, string id, string name)
    {
        _device = device;
        Id = id;
        Name = name;
        _analyzer = new MicAnalyzer(_detector);
        Speakers.Recall(name, _echo);
        try
        {
            _capture = new WasapiCapture(device, useEventSync: true, audioBufferMillisecondsLength: 20)
            {
                WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(AudioFormat.SampleRate, 1),
            };
            RawCapture.TryEnable(_capture);
            _capture.DataAvailable += OnData;
            _capture.RecordingStopped += (_, e) =>
            {
                if (_paused && e.Exception is null) return;
                StopReason = e.Exception;
                _stopped = true;
            };
            _capture.StartRecording();
            UnmuteOurselves(device);
        }
        catch
        {
            _capture?.Dispose();
            _detector.Dispose();
            throw;
        }
    }

    /// <summary>Our own recording may have been muted in the Windows mixer, or by an earlier version.</summary>
    private static void UnmuteOurselves(MMDevice device)
    {
        try
        {
            SessionCollection sessions = device.AudioSessionManager.Sessions;
            for (int i = 0; i < sessions.Count; i++)
            {
                using AudioSessionControl session = sessions[i];
                if (session.GetProcessID == Environment.ProcessId && session.SimpleAudioVolume.Mute && !device.AudioEndpointVolume.Mute)
                {
                    session.SimpleAudioVolume.Mute = false;
                    Log.Write($"Our recording of {device.FriendlyName} was muted; unmuted it");
                }
            }
        }
        catch (Exception ex) { Log.Write($"Cannot check our own mute: {ex.Message}"); }
    }

    public string Id { get; }
    public string Name { get; }
    public MicBuffer Buffer { get; } = new();

    /// <summary>The switch in the Windows sound settings, which many headset buttons use too.</summary>
    public bool MutedInWindows
    {
        get { try { return _device.AudioEndpointVolume.Mute; } catch (Exception ex) when (ex is COMException or InvalidCastException or ObjectDisposedException) { return false; } }
        set { try { _device.AudioEndpointVolume.Mute = value; } catch (Exception ex) when (ex is COMException or InvalidCastException or ObjectDisposedException) { Log.Write($"{Name}: {ex.Message}"); } }
    }
    public bool Usable => !_paused && !NeedsReopen;
    public bool Paused => _paused;

    /// <summary>Stops recording, but keeps everything ready so that <see cref="Resume"/> takes a few milliseconds.</summary>
    public void Pause()
    {
        if (_paused || _stopped) return;
        _paused = true;
        _capture.StopRecording();
        lock (_gate) _stats = Silent;
    }

    public void Resume()
    {
        if (!_paused) return;
        try
        {
            for (int i = 0; i < 100 && _capture.CaptureState != CaptureState.Stopped; i++) Thread.Sleep(2); // paused a moment ago
            _filled = 0;
            Interlocked.Exchange(ref _lastDataTick, Environment.TickCount64);
            _capture.StartRecording();
        }
        catch (Exception ex) { StopReason = ex; _stopped = true; } // opened anew by the manager
        _paused = false;
    }
    public Exception? StopReason { get; private set; }
    public (double Seconds, double Db, int Found) EchoReport() => _echo.Report();
    /// <summary>It hears the speakers of this PC, which are taken out.</summary>
    public bool HearsSpeakers => Speakers.Sound is not null && _echo.Hears;
    public long Frames => Interlocked.Read(ref _frames);
    public FrameStats Stats { get { lock (_gate) return _stats; } }

    /// <summary>True when the stream ended or stopped delivering data and must be reopened.</summary>
    public bool NeedsReopen =>
        _stopped || !_paused && Environment.TickCount64 - Interlocked.Read(ref _lastDataTick) > StallMs;

    private void OnData(object? sender, WaveInEventArgs e)
    {
        Interlocked.Exchange(ref _lastDataTick, Environment.TickCount64);
        ReadOnlySpan<float> samples = MemoryMarshal.Cast<byte, float>(e.Buffer.AsSpan(0, e.BytesRecorded));
        while (samples.Length > 0)
        {
            int n = Math.Min(samples.Length, _frame.Length - _filled);
            samples[..n].CopyTo(_frame.AsSpan(_filled));
            samples = samples[n..];
            _filled += n;
            if (_filled < _frame.Length) continue;
            _filled = 0;
            // First of all, so that the speakers neither count as a voice nor decide the mic.
            if (Speakers.Sound is { } played)
            {
                if (_heardIn != played) (_heardIn, _played) = (played, new PlayedSound.Reader(played));
                _played!.Read(_reference, Speakers.Now);
                _echo.Process(_frame, _reference);
            }
            FrameStats stats = _analyzer.Process(_frame);
            if (Speakers.Sound is not null && _echo.OnlySpeakers) stats = stats with { IsVoice = false, NoiseFloorDb = Math.Max(stats.NoiseFloorDb, stats.RmsDb) };
            lock (_gate) _stats = stats;
            Buffer.Write(_frame);
            Interlocked.Increment(ref _frames);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        // Joins the capture thread, so the detector is no longer in use afterwards.
        try { _capture.Dispose(); } catch (Exception ex) { Log.Write($"Closing {Name}: {ex.Message}"); }
        Speakers.Remember(Name, _echo);
        _detector.Dispose();
        _device.Dispose();
    }
}
