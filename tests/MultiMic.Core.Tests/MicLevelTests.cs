using MultiMic.Core;

namespace MultiMic.Core.Tests;

public class MicLevelTests
{
    private static float[] Tone(float db) =>
        [.. Enumerable.Range(0, AudioFormat.FrameSamples).Select(i => MathF.Pow(10, db / 20) * MathF.Sqrt(2) * MathF.Sin(2 * MathF.PI * 200 * i / 48000f))];
    private static float Db(float[] f) => 10 * MathF.Log10(f.Sum(x => x * x) / f.Length);

    private static float Run(MicLevel level, float db, int frames, bool voice = true, bool on = true)
    {
        float[] f = [];
        for (int i = 0; i < frames; i++)
        {
            f = Tone(db);
            level.Learn(new FrameStats(db, -80, voice, false));
            level.Apply(f, on);
        }
        return Db(f);
    }

    [Theory]
    [InlineData(-45)] // a quiet headset mic
    [InlineData(-25)] // a table mic
    [InlineData(-15)]
    public void Every_mic_ends_up_equally_loud(float db) => Assert.Equal(MicLevel.TargetDb, Run(new MicLevel(), db, 300), 1.5f);

    [Fact]
    public void Quiet_mic_is_loud_enough_from_the_first_word() => Assert.InRange(Run(new MicLevel(), -45, 2), MicLevel.TargetDb - 5, MicLevel.TargetDb + 3);

    [Fact]
    public void Silence_does_not_turn_the_noise_up()
    {
        var level = new MicLevel();
        Run(level, -25, 300);
        float before = level.GainDb;
        Run(level, -80, 6000, voice: false);
        Assert.Equal(before, level.GainDb);
    }

    [Fact]
    public void Boost_has_a_limit_and_never_clips()
    {
        var level = new MicLevel();
        Run(level, -70, 500);
        Assert.Equal(30, level.GainDb, 0.1f);
        float[] shout = Tone(-6);
        level.Apply(shout, true);
        Assert.True(shout.Max() <= 1);
    }

    [Fact]
    public void Off_leaves_the_sound_as_it_is() => Assert.Equal(-45, Run(new MicLevel(), -45, 50, on: false), 0.1f);
}
