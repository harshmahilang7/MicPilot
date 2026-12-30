namespace MultiMic.Voice;

/// <summary>Converts between 48 and 16 kHz as the sound arrives. Adds about 0.7 ms each way.</summary>
public sealed class Resampler
{
    private const int Taps = 69;
    private static readonly float[] Filter = Design();
    private readonly float[] _history = new float[Taps];
    private int _at, _phase;

    public float[] Down(ReadOnlySpan<float> samples)
    {
        var result = new List<float>(samples.Length / 3 + 1);
        foreach (float s in samples)
        {
            Push(s);
            if (_phase == 0) result.Add(Sum());
            _phase = (_phase + 1) % 3;
        }
        return [.. result];
    }

    public float[] Up(ReadOnlySpan<float> samples)
    {
        var result = new float[samples.Length * 3];
        for (int i = 0; i < result.Length; i++)
        {
            Push(i % 3 == 0 ? samples[i / 3] * 3 : 0);
            result[i] = Sum();
        }
        return result;
    }

    private void Push(float s) { _history[_at] = s; _at = (_at + 1) % Taps; }

    private float Sum()
    {
        float sum = 0;
        for (int i = 0; i < Taps; i++) sum += _history[(_at + i) % Taps] * Filter[i];
        return sum;
    }

    /// <summary>Low-pass at 7.2 kHz: windowed sinc.</summary>
    private static float[] Design()
    {
        var f = new double[Taps];
        const double cut = 7200.0 / 48000;
        for (int i = 0; i < Taps; i++)
        {
            double x = i - (Taps - 1) / 2.0;
            double sinc = x == 0 ? 2 * cut : Math.Sin(2 * Math.PI * cut * x) / (Math.PI * x);
            f[i] = sinc * (0.42 - 0.5 * Math.Cos(2 * Math.PI * i / (Taps - 1)) + 0.08 * Math.Cos(4 * Math.PI * i / (Taps - 1)));
        }
        double total = f.Sum();
        return [.. f.Select(v => (float)(v / total))];
    }
}
