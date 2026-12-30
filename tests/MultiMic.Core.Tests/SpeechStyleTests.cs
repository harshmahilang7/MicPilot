using MultiMic.Core;

namespace MultiMic.Core.Tests;

public class SpeechStyleTests
{
    /// <summary>A buzz with overtones, like a voice, whose pitch swings by some semitones.</summary>
    private static float[] Voice(double hz, double swing)
    {
        var s = new float[AudioFormat.SampleRate * 5];
        double phase = 0;
        for (int i = 0; i < s.Length; i++)
        {
            phase += hz * Math.Pow(2, swing * Math.Sin(2 * Math.PI * i / 24000.0) / 12) / AudioFormat.SampleRate;
            for (int k = 1; k <= 8; k++) s[i] += (float)(0.2 / k * Math.Sin(2 * Math.PI * k * phase));
        }
        return s;
    }

    [Theory]
    [InlineData(100)]
    [InlineData(150)]
    [InlineData(230)]
    [InlineData(330)]
    public void Pitch_is_measured_without_octave_errors(double hz) => Assert.Equal(hz, SpeechStyle.Measure(Voice(hz, 0))!.Value.PitchHz, hz * 0.03);

    [Theory]
    [InlineData(120, 2, VoiceStyle.Normal)]
    [InlineData(150, 2, VoiceStyle.HighPitch)]
    [InlineData(105, 2, VoiceStyle.LowPitch)]
    [InlineData(120, 5, VoiceStyle.Expressive)]
    public void Clips_are_sorted_against_the_usual_voice(double hz, double swing, VoiceStyle expected)
    {
        PitchStats usual = SpeechStyle.Measure(Voice(120, 2))!.Value;
        PitchStats clip = SpeechStyle.Measure(Voice(hz, swing))!.Value;
        Assert.Equal(expected, SpeechStyle.Compare(clip, [.. Enumerable.Repeat(usual, 6)]));
        Assert.Equal(VoiceStyle.Normal, SpeechStyle.Compare(clip, [usual]));
    }

    [Fact]
    public void Noise_has_no_pitch()
    {
        var random = new Random(1);
        Assert.Null(SpeechStyle.Measure([.. Enumerable.Range(0, 240000).Select(_ => (float)random.NextDouble() - 0.5f)]));
    }
}
