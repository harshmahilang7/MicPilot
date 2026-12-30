namespace MultiMic.Core;

/// <summary>
/// Collects short clips of the registered person through the day. A clip is kept only when voice
/// isolation let practically all of it through, from start to end: anyone else in it, even
/// briefly, and it is thrown away.
/// </summary>
public sealed class VoiceSampler
{
    private const int Pause = 60, Longest = 1200, LeastSpeech = 400, Window = 50; // frames of 10 ms
    private const double WholeDb = -1.5, WindowDb = -5;

    private readonly List<float> _clip = [];
    private double _heard, _passed, _windowHeard, _windowPassed;
    private int _speech, _windowSpeech, _silence;
    private bool _bad;
    private double _restMs;

    /// <summary>Time between two clips, so that they come from different moments.</summary>
    public double EveryMs { get; init; } = 5 * 60_000;

    /// <summary>False while resting: nothing needs to be analysed then.</summary>
    public bool Wants => _restMs <= 0;

    /// <summary>Returns a finished clip, or null.</summary>
    /// <param name="passed">What voice isolation made of the same frame.</param>
    public float[]? Feed(ReadOnlySpan<float> heard, ReadOnlySpan<float> passed, bool voice)
    {
        if (!Wants) { _restMs -= AudioFormat.FrameMs; return null; }
        if (!voice && _clip.Count == 0) return null;
        _clip.AddRange(heard);
        _silence = voice ? 0 : _silence + 1;
        if (voice)
        {
            double h = Power(heard), p = Power(passed);
            _heard += h; _passed += p; _windowHeard += h; _windowPassed += p;
            _speech++;
            if (++_windowSpeech == Window)
            {
                _bad |= Db(_windowPassed, _windowHeard) < WindowDb;
                (_windowHeard, _windowPassed, _windowSpeech) = (0, 0, 0);
            }
        }
        if (_silence < Pause && _clip.Count < Longest * AudioFormat.FrameSamples) return null;

        bool keep = !_bad && _speech >= LeastSpeech && Db(_passed, _heard) >= WholeDb;
        float[]? result = keep ? [.. _clip] : null;
        Reset();
        if (keep) _restMs = EveryMs;
        return result;
    }

    /// <summary>Forgets the clip in progress, for example on mute.</summary>
    public void Reset()
    {
        _clip.Clear();
        (_heard, _passed, _windowHeard, _windowPassed) = (0, 0, 0, 0);
        (_speech, _windowSpeech, _silence, _bad) = (0, 0, 0, false);
    }

    private static double Power(ReadOnlySpan<float> s) { double sum = 0; foreach (float x in s) sum += x * x; return sum; }
    private static double Db(double a, double b) => 10 * Math.Log10((a + 1e-12) / (b + 1e-12));
}
