namespace MultiMic.Core;

/// <summary>Removes every voice but one. Must not block: it is called by the audio thread.</summary>
public interface IVoiceFilter : IDisposable
{
    /// <summary>Replaces the frame with the isolated sound, silence while still starting.</summary>
    void Process(Span<float> frame);
    /// <summary>It keeps breaking down, so what it returns is of no use.</summary>
    bool Failed { get; }
}

/// <summary>
/// "Only my voice". The filter exists only while this is on or a voice is being registered;
/// otherwise nothing is loaded.
/// </summary>
/// <param name="create">Starts a filter for the person in the given recording.</param>
public sealed class VoiceStage(Func<float[], IVoiceFilter> create, VoiceSampler? sampler = null)
{
    private const float OtherDb = -12, Smooth = 0.05f; // about 200 ms

    private readonly Lock _gate = new();
    private readonly float[] _raw = new float[AudioFormat.FrameSamples], _wet = new float[AudioFormat.FrameSamples];
    private IVoiceFilter? _filter;
    private float[]? _filterVoice, _voice;
    private VoiceRegistration? _registration;
    private bool _on, _failed, _otherVoice;
    private float _mix, _heard, _passed;

    /// <summary>Raised on the audio thread when a new voice has passed its check.</summary>
    public event Action<float[]>? Registered;

    /// <summary>Raised on the audio thread with a clip in which only the registered person speaks.</summary>
    public event Action<float[]>? Sampled;

    /// <summary>Collects such clips now and then. The sound that is sent stays as it is.</summary>
    public bool Collecting { get => _collecting; set => _collecting = value; }
    private volatile bool _collecting;
    private readonly VoiceSampler _sampler = sampler ?? new VoiceSampler();
    private int _sinceVoice = 1_000_000;

    /// <summary>False while no app is recording: the work would be thrown away.</summary>
    public bool Needed { get; set; } = true;
    /// <summary>Keeps it running so the levels can be shown.</summary>
    public bool Watching { get; set; }

    public bool On { get { lock (_gate) return _on; } set { lock (_gate) _on = value; } }
    public bool HasVoice { get { lock (_gate) return _voice is not null; } }
    public bool Loaded { get { lock (_gate) return _filter is not null; } }
    /// <summary>On, but not working: the sound passes unfiltered.</summary>
    public bool Failed => _failed;
    /// <summary>Someone is heard, but it is not the registered person.</summary>
    public bool OtherVoice => _otherVoice;
    public VoiceStep Step { get { lock (_gate) return _registration?.Step ?? VoiceStep.None; } }
    public int Progress { get { lock (_gate) return _registration?.Progress ?? 0; } }
    public float HeardDb => ToDb(_heard);
    public float PassedDb => ToDb(_passed);

    public void SetVoice(float[]? voice) { lock (_gate) _voice = voice; }
    public void Register(double recordSeconds = 10) { lock (_gate) _registration = new VoiceRegistration { RecordSeconds = recordSeconds }; }
    public void CancelRegistration() { lock (_gate) _registration = null; }

    public void Process(Span<float> frame, bool voice)
    {
        float[]? registered = null, clip = null;
        lock (_gate)
        {
            frame.CopyTo(_raw);
            _registration?.Record(_raw, voice);
            _sinceVoice = voice ? 0 : Math.Min(_sinceVoice + 1, 1_000_000);
            // For samples alone it is loaded only while the user talks and a clip is due.
            bool sampling = _collecting && _sampler.Wants && _sinceVoice < 3000;
            bool checking = _registration?.Step == VoiceStep.Checking;
            float[]? wanted = checking ? _registration!.Sample : _on || sampling ? _voice : null;
            bool replace = _on && _voice is not null; // while only checking, the sound itself stays as it was

            if (wanted is not null && !ReferenceEquals(wanted, _filterVoice))
            {
                _filter?.Dispose();
                _filter = create(wanted);
                _filterVoice = wanted;
            }
            bool collect = _collecting && !checking && _voice is not null;
            bool listen = collect && sampling && _sinceVoice < 100;
            bool run = _filter is not null && (_on && Needed || Watching || checking || listen);
            if (run)
            {
                _raw.CopyTo(_wet, 0);
                _filter!.Process(_wet);
            }
            else Array.Clear(_wet);
            _failed = _filter?.Failed == true && wanted is not null;
            if (checking && _failed) _registration!.Fail();
            else if (checking) _registration!.Check(_raw, _wet, voice);

            if (collect && (_filter is { Failed: false } || !_sampler.Wants)) clip = _sampler.Feed(_raw, _wet, voice);
            else _sampler.Reset();

            float target = replace && !_failed ? 1 : 0;
            for (int i = 0; i < frame.Length; i++)
            {
                _mix = Math.Clamp(_mix + Math.Sign(target - _mix) / (float)frame.Length, 0, 1);
                frame[i] = _raw[i] * (1 - _mix) + _wet[i] * _mix;
            }

            if (wanted is null && _mix <= 0 && _filter is not null)
            {
                _filter.Dispose();
                _filter = null;
                _filterVoice = null;
            }

            _heard += (Power(_raw) - _heard) * Smooth;
            _passed += (Power(run ? _wet : _raw) - _passed) * Smooth;
            _otherVoice = run && replace && !_failed && voice && PassedDb - HeardDb < OtherDb;

            if (_registration is { Step: VoiceStep.Done, Sample: { } sample } && !ReferenceEquals(sample, _voice))
                registered = _voice = sample;
        }
        if (registered is not null) Registered?.Invoke(registered);
        if (clip is not null) Sampled?.Invoke(clip);
    }

    /// <summary>Ends the filter, for shutdown.</summary>
    public void Stop() { lock (_gate) { _on = _collecting = false; _registration = null; _filter?.Dispose(); _filter = null; _filterVoice = null; } }

    private static float Power(float[] s) { float sum = 0; foreach (float x in s) sum += x * x; return sum / s.Length; }
    private static float ToDb(float power) => power <= 1e-10f ? -100 : 10 * MathF.Log10(power);
}
