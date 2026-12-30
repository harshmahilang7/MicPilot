namespace MultiMic.Core;

public enum VoiceStep { None, Recording, Checking, Done, Failed }

/// <summary>
/// Registers one person's voice in two parts: they speak, then speak again so it can be proven
/// that their voice gets through. Counts only time with speech, so pauses do not matter.
/// </summary>
public sealed class VoiceRegistration
{
    private const int SampleFrames = 600;  // the 6 seconds that are kept
    private const int HangoverFrames = 20; // keeps word endings
    /// <summary>In tests own voices lost at most 3 dB and other people at least 16 dB.</summary>
    public const double KeptDb = -6;

    private readonly List<float> _spoken = [];
    private int _sinceVoice = int.MaxValue, _frames;
    private double _heard, _passed;

    public double RecordSeconds { get; init; } = 10;
    public double CheckSeconds { get; init; } = 5;
    public VoiceStep Step { get; private set; } = VoiceStep.Recording;
    public float[]? Sample { get; private set; }

    /// <summary>0 to 100 within the current step.</summary>
    public int Progress => Step switch
    {
        VoiceStep.Recording => (int)Math.Min(100, _spoken.Count / (RecordSeconds * AudioFormat.SampleRate) * 100),
        VoiceStep.Checking => (int)Math.Min(100, _frames * AudioFormat.FrameMs / (CheckSeconds * 10)),
        _ => 100,
    };

    public void Record(ReadOnlySpan<float> frame, bool voice)
    {
        if (Step != VoiceStep.Recording) return;
        _sinceVoice = voice ? 0 : _sinceVoice == int.MaxValue ? _sinceVoice : _sinceVoice + 1;
        if (_sinceVoice > HangoverFrames) return;
        _spoken.AddRange(frame);
        if (_spoken.Count < RecordSeconds * AudioFormat.SampleRate) return;
        Sample = Loudest([.. _spoken]);
        _spoken.Clear();
        Step = VoiceStep.Checking;
    }

    /// <param name="passed">What voice isolation let through at that moment.</param>
    public void Check(ReadOnlySpan<float> heard, ReadOnlySpan<float> passed, bool voice)
    {
        if (Step != VoiceStep.Checking || !voice) return;
        foreach (float s in heard) _heard += s * s;
        foreach (float s in passed) _passed += s * s;
        if (++_frames * AudioFormat.FrameMs < CheckSeconds * 1000) return;
        Step = 10 * Math.Log10((_passed + 1e-12) / (_heard + 1e-12)) >= KeptDb ? VoiceStep.Done : VoiceStep.Failed;
    }

    public void Fail() => Step = VoiceStep.Failed;

    private static float[] Loudest(float[] all)
    {
        int length = Math.Min(all.Length, SampleFrames * AudioFormat.FrameSamples), best = 0;
        double most = -1;
        for (int at = 0; at + length <= all.Length; at += AudioFormat.SampleRate / 4)
        {
            double power = 0;
            for (int i = at; i < at + length; i++) power += all[i] * all[i];
            if (power > most) { most = power; best = at; }
        }
        return all[best..(best + length)];
    }
}
