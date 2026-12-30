namespace MultiMic.Core;

public enum NoiseLevel { Off, Low, Medium, High }

/// <summary>Removes background noise from one 10 ms frame in place. The result is one frame late.</summary>
public interface INoiseSuppressor : IDisposable
{
    void Process(Span<float> frame);
}

/// <summary>
/// Applies the suppressor at the chosen strength. Weaker levels keep some of the original, which
/// sounds more natural. When off the suppressor is not even loaded: no CPU, no memory, no delay.
/// </summary>
/// <param name="create">Loads the suppressor, or returns null when it is unavailable.</param>
public sealed class NoiseStage(Func<INoiseSuppressor?>? create)
{
    private readonly float[] _dry = new float[AudioFormat.FrameSamples];
    private readonly float[] _dryLate = new float[AudioFormat.FrameSamples];
    private readonly float[] _wet = new float[AudioFormat.FrameSamples];
    private NoiseLevel _applied = NoiseLevel.Off;
    private INoiseSuppressor? _suppressor;
    private bool _unavailable = create is null;

    private volatile NoiseLevel _level = NoiseLevel.Medium;
    public NoiseLevel Level { get => _level; set => _level = value; }
    /// <summary>False while no app is recording: the work would be thrown away.</summary>
    public bool Needed { get; set; } = true;
    public bool Loaded => _suppressor is not null;

    // How much of the noise stays: about -10, -20 dB and none.
    private static float Keep(NoiseLevel level) => level switch { NoiseLevel.Low => 0.32f, NoiseLevel.Medium => 0.1f, _ => 0 };

    public void Process(Span<float> frame)
    {
        NoiseLevel level = _unavailable || !Needed ? NoiseLevel.Off : Level, before = _applied;
        if (level != NoiseLevel.Off && _suppressor is null)
        {
            _suppressor = create!();
            if (_suppressor is null) { _unavailable = true; level = NoiseLevel.Off; }
        }
        _applied = level;
        frame.CopyTo(_dry);
        if (level != NoiseLevel.Off || before != NoiseLevel.Off)
        {
            frame.CopyTo(_wet);
            _suppressor!.Process(_wet);
            for (int i = 0; i < frame.Length; i++)
            {
                float t = (float)(i + 1) / frame.Length; // blends when the level changes
                frame[i] = Mix(before, i) * (1 - t) + Mix(level, i) * t;
            }
            FillHoles(frame);
        }
        if (level == NoiseLevel.Off) { _suppressor?.Dispose(); _suppressor = null; }
        _dry.CopyTo(_dryLate, 0);
    }

    private double _floor = 1;
    private float _fill;
    private int _sinceSpeech = 1000;

    /// <summary>
    /// The suppressor now and then drops 10 to 20 ms in the middle of a word, which is heard as
    /// crackling. Right after speech, a sound well above the background that it removed is such a
    /// hole, and the original is put back.
    /// </summary>
    private void FillHoles(Span<float> frame)
    {
        double dry = Power(_dryLate), wet = Power(_wet);
        _floor = Math.Max(1e-10, dry < _floor ? _floor + (dry - _floor) * 0.3 : Math.Min(dry, _floor * 1.0023)); // up 1 dB per second
        bool loud = dry > _floor * 10;
        _sinceSpeech = loud && wet > dry * 0.3 ? 0 : _sinceSpeech + 1;
        float target = loud && _sinceSpeech is > 0 and <= 15 && wet < dry * 0.25 ? 0.8f : 0;
        if (target == 0 && _fill == 0) return;
        for (int i = 0; i < frame.Length; i++)
        {
            float f = _fill + (target - _fill) * Math.Min(1, i / 96f); // 2 ms
            frame[i] += (_dryLate[i] - frame[i]) * f;
        }
        _fill = target;
    }

    private static double Power(float[] s) { double sum = 0; foreach (float x in s) sum += x * x; return sum / s.Length; }

    private float Mix(NoiseLevel level, int i) =>
        level == NoiseLevel.Off ? _dry[i] : _wet[i] + (_dryLate[i] - _wet[i]) * Keep(level);
}
