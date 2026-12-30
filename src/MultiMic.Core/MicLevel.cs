namespace MultiMic.Core;

/// <summary>
/// Learns how loud speech is on one mic and brings it to a common level, so that a quiet headset
/// mic and a loud table mic sound the same and a switch is not heard. Only speech teaches it:
/// silence never turns the noise up.
/// </summary>
public sealed class MicLevel
{
    public const float TargetDb = -22;
    private const float MaxBoostDb = 30, MaxCutDb = -12;
    private const float Louder = 0.03f, Quieter = 0.004f; // per 10 ms of speech
    private const float MaxStepDb = 0.3f;

    private const float Forgets = 0.0001f; // about 100 s of speech
    private const float StillNear = 10;
    private float? _usualDb;

    private float? _speechDb;
    private float _gainDb;
    private float _applied = 1;

    public float GainDb => _gainDb;

    public void Learn(in FrameStats stats)
    {
        if (!stats.IsVoice || stats.IsFaulty) return;
        float usual = _usualDb ?? stats.RmsDb;
        _usualDb = usual + (stats.RmsDb - usual) * (stats.RmsDb > usual ? Louder : Forgets);
        bool first = _speechDb is null;
        float speech = _speechDb ?? stats.RmsDb + 3; // the start of a word is quieter than the word
        _speechDb = speech += (stats.RmsDb - speech) * (stats.RmsDb > speech ? Louder : Quieter);
        float wanted = Math.Clamp(TargetDb - speech, MaxCutDb, MaxBoostDb);
        _gainDb = first ? wanted : _gainDb + Math.Clamp(wanted - _gainDb, -MaxStepDb, MaxStepDb);
    }

    /// <summary>
    /// How much fainter the voice is, in dB and weighted, than this mic usually hears it: the headset was taken off
    /// or lies elsewhere. A headset that suppresses noise is silent between words, so by its
    /// signal-to-noise alone it would still look better than the mic right in front of the user.
    /// </summary>
    public float Faintness(in FrameStats stats) => stats.IsVoice && _usualDb is { } usual ? 1.5f * Math.Max(0, usual - stats.RmsDb - StillNear) : 0;

    /// <param name="on">Off returns smoothly to the original level.</param>
    public void Apply(Span<float> frame, bool on)
    {
        float target = on ? MathF.Pow(10, _gainDb / 20) : 1;
        float step = (target - _applied) / frame.Length;
        if (target == 1 && _applied == 1) return;
        foreach (ref float s in frame)
        {
            _applied += step;
            s = Limit(s * _applied);
        }
        _applied = target;
    }

    /// <summary>Unchanged up to 0.7, then bends towards 1 instead of clipping.</summary>
    private static float Limit(float x)
    {
        const float knee = 0.7f;
        float size = Math.Abs(x);
        return size <= knee ? x : MathF.CopySign(knee + (1 - knee) * MathF.Tanh((size - knee) / (1 - knee)), x);
    }
}
