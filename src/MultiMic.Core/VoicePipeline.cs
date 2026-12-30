namespace MultiMic.Core;

public interface IMicSource
{
    string Id { get; }
    bool Usable { get; }
    FrameStats Stats { get; }
    MicBuffer Buffer { get; }
}

/// <summary>
/// Produces the single voice stream: selects a mic, crossfades on a switch, applies volume and
/// mute. Always returns a frame, silent if need be, so the virtual mic never stops.
/// Called from one thread.
/// </summary>
public sealed class VoicePipeline(Func<INoiseSuppressor?>? noiseSuppressor = null, VoiceStage? voice = null, TranslateStage? translate = null)
{
    private const float RampPerSample = 1f / AudioFormat.FrameSamples; // full scale in 10 ms
    private const double MutedSpeechMs = 700;

    private sealed class Voice
    {
        public readonly float[] Frame = new float[AudioFormat.FrameSamples];
        public float Phase; // 0 silent, 1 fully live
        public bool Present;
        public required MicLevel Level;
    }

    private readonly Dictionary<string, Voice> _voices = [];
    private readonly Dictionary<string, MicLevel> _levels = []; // kept while a mic is closed
    private MicState[] _states = [];
    private float _gain;
    private double _mutedSpeechMs;

    public SourceSelector Selector { get; } = new();
    public MuteController Mute { get; } = new();
    public NoiseStage Noise { get; } = new(noiseSuppressor);
    /// <summary>Gets the clean voice of the user, not while muted and before any translation.</summary>
    public HeardVoice? Heard { get; set; }
    public delegate void HeardVoice(ReadOnlySpan<float> frame, bool voice);
    public double CrossfadeMs { get; set; } = 30;
    private volatile bool _evenLevel = true;
    /// <summary>Brings every mic to the same loudness.</summary>
    public bool EvenLevel { get => _evenLevel; set => _evenLevel = value; }

    private volatile float _volume = 1;
    /// <summary>0 to 1.5, where 1 is unchanged.</summary>
    public float Volume { get => _volume; set => _volume = Math.Clamp(value, 0, 1.5f); }

    private volatile bool _open, _speakingWhileMuted;
    public bool Open => _open;
    public bool SpeakingWhileMuted => _speakingWhileMuted;

    /// <param name="mics">Most preferred first.</param>
    public void ProduceFrame(IReadOnlyList<IMicSource> mics, Span<float> output)
    {
        if (_states.Length != mics.Count) _states = new MicState[mics.Count];
        for (int i = 0; i < mics.Count; i++)
        {
            FrameStats f = mics[i].Stats;
            float faint = _voices.TryGetValue(mics[i].Id, out Voice? open) ? open.Level.Faintness(f) : 0;
            _states[i] = new MicState(mics[i].Id, i, mics[i].Usable && !f.IsFaulty, f.IsVoice, f.SnrDb - faint);
        }
        Selector.Hold = voice?.OtherVoice == true;
        string? before = Selector.ActiveId, active = Selector.Update(_states, AudioFormat.FrameMs);
        if (active != before && Selector.MissedMs > 0) mics.FirstOrDefault(m => m.Id == active)?.Buffer.Rewind(Selector.MissedMs);

        output.Clear();
        foreach (Voice v in _voices.Values) v.Present = false;
        float step = (float)(1000.0 / (CrossfadeMs * AudioFormat.SampleRate));
        foreach (IMicSource mic in mics)
        {
            if (!_voices.TryGetValue(mic.Id, out Voice? part)) _voices[mic.Id] = part = new Voice { Level = _levels.TryGetValue(mic.Id, out MicLevel? known) ? known : _levels[mic.Id] = new MicLevel() };
            part.Present = true;
            mic.Buffer.Read(part.Frame); // every mic is read, so all stay in step
            part.Level.Learn(mic.Stats);
            part.Level.Apply(part.Frame, EvenLevel);
            bool live = mic.Id == active;
            if (!live && part.Phase <= 0) continue;
            for (int i = 0; i < output.Length; i++)
            {
                part.Phase = Math.Clamp(part.Phase + (live ? step : -step), 0, 1);
                output[i] += part.Frame[i] * MathF.Sin(part.Phase * MathF.PI / 2);
            }
        }
        foreach (string gone in _voices.Where(v => !v.Value.Present).Select(v => v.Key).ToList()) _voices.Remove(gone);

        bool voiceNow = false;
        foreach (MicState s in _states) voiceNow |= s.Id == active && s.IsVoice;
        // First, so that it gets the natural sound it was trained on.
        voice?.Process(output, voiceNow);
        Noise.Process(output);

        if (!Mute.Muted) Heard?.Invoke(output, voiceNow && voice?.OtherVoice != true);
        bool wasOpen = _open;
        _open = Mute.Update(AudioFormat.FrameMs);
        float target = _open ? Volume : 0;
        if (translate is not null)
        {
            bool translating = translate.Active, muted = Mute.Muted;
            if (translating && !_open) output.Clear();
            translate.Process(output, voiceNow && _open && voice?.OtherVoice != true, muted || !Noise.Needed, released: wasOpen && !_open, keyUp: Mute.Mode == TalkMode.PushToTalk && !Mute.Held);
            // The answer comes after the talk key is released, so only a real mute may silence it.
            if (translating) target = muted ? 0 : Volume;
        }
        for (int i = 0; i < output.Length; i++)
        {
            _gain += Math.Clamp(target - _gain, -RampPerSample, RampPerSample);
            output[i] = Math.Clamp(output[i] * _gain, -1, 1);
        }

        voiceNow &= voice?.OtherVoice != true; // someone else talking needs no "you're muted"
        _mutedSpeechMs = !Mute.Muted ? 0
            : Math.Clamp(_mutedSpeechMs + (voiceNow ? AudioFormat.FrameMs : -AudioFormat.FrameMs / 2), 0, MutedSpeechMs);
        _speakingWhileMuted = _mutedSpeechMs >= MutedSpeechMs;
    }
}
