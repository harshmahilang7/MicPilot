namespace MultiMic.Core;

/// <summary>
/// Hands audio from a capture thread to the output thread. Absorbs jitter and the small speed
/// difference between device clocks, with short fades instead of clicks.
/// </summary>
public sealed class MicBuffer
{
    private const int Frame = AudioFormat.FrameSamples;
    private const int MaxStartLevel = Frame * 3;
    private const int Slack = Frame * 2; // this much above the start level, catch up

    // Audio collected before playing starts. Begins at 10 ms for the lowest delay and grows by
    // 5 ms each time this mic turns out to deliver too irregularly for that.
    private int _startLevel = Frame;

    private readonly float[] _ring = new float[Frame * 64]; // also keeps what was played, for Rewind
    private readonly Lock _gate = new();
    private int _read, _count;
    private bool _playing, _late;
    private long _written;
    private float _loud;

    /// <summary>How often audio ran out while playing.</summary>
    public int Starved { get; private set; }
    /// <summary>How often it had to jump ahead because too much audio had piled up.</summary>
    public int Skipped { get; private set; }

    public int Count { get { lock (_gate) return _count; } }

    public void Write(ReadOnlySpan<float> samples)
    {
        lock (_gate)
        {
            foreach (float s in samples)
            {
                _ring[(_read + _count) % _ring.Length] = s;
                _written++;
                if (_count < _ring.Length) _count++;
                else _read = (_read + 1) % _ring.Length;
            }
        }
    }

    /// <summary>Fills one frame, with silence when there is not enough audio.</summary>
    public void Read(Span<float> frame)
    {
        lock (_gate)
        {
            bool starting = !_playing;
            if (starting && _count < _startLevel)
            {
                frame.Clear();
                return;
            }
            _playing = true;

            if (_late)
            {
                // Rewound: behind on purpose. Catches up in pauses, where nobody hears it.
                float power = 0;
                for (int i = 0; i < Math.Min(_count, Frame); i++) power += At(i) * At(i);
                _loud = Math.Max(power, _loud * 0.99f);
                if (_count <= _startLevel + Slack) _late = false;
                else if (power < _loud * 0.01f && _count >= Frame * 2) Drop(Frame);
            }
            else if (_count > _startLevel + Slack)
            {
                // Too much delay: blend into the audio that is the start level from the end.
                int skip = _count - _startLevel;
                Skipped++;
                for (int i = 0; i < frame.Length; i++)
                {
                    float t = (float)i / frame.Length;
                    frame[i] = At(i) * (1 - t) + At(i + skip) * t;
                }
                Drop(skip + frame.Length);
                return;
            }

            int available = Math.Min(_count, frame.Length);
            for (int i = 0; i < available; i++) frame[i] = At(i);
            frame[available..].Clear();
            Drop(available);

            if (starting)
                for (int i = 0; i < available; i++) frame[i] *= (float)i / frame.Length;
            if (available < frame.Length)
            {
                for (int i = 0; i < available; i++) frame[i] *= 1 - (float)i / available;
                _playing = false;
                Starved++;
                _startLevel = Math.Min(_startLevel + Frame / 2, MaxStartLevel);
            }
        }
    }

    /// <summary>
    /// Plays the last moments again, so that a word that began before this mic was chosen is
    /// complete. The delay is made up for in the next pauses.
    /// </summary>
    public void Rewind(double ms)
    {
        lock (_gate)
        {
            int samples = (int)Math.Min((long)(ms * AudioFormat.SampleRate / 1000), Math.Min(_written - _count, _ring.Length - _count - Frame * 8));
            if (samples <= 0) return;
            _read = (_read - samples + _ring.Length) % _ring.Length;
            _count += samples;
            (_late, _playing, _loud) = (true, true, 0);
        }
    }

    private float At(int offset) => _ring[(_read + offset) % _ring.Length];

    private void Drop(int n)
    {
        _read = (_read + n) % _ring.Length;
        _count -= n;
    }
}
