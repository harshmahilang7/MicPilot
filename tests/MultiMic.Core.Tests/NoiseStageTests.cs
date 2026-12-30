using MultiMic.Core;

namespace MultiMic.Core.Tests;

public class NoiseStageTests
{
    /// <summary>Like the real one: a frame late. Removes everything, or nothing.</summary>
    private sealed class Fake(bool removeAll) : INoiseSuppressor
    {
        private float[] _late = new float[AudioFormat.FrameSamples];
        public void Process(Span<float> frame)
        {
            float[] now = frame.ToArray();
            if (removeAll) frame.Clear(); else _late.CopyTo(frame);
            _late = now;
        }
        public void Dispose() => Disposed = true;
        public bool Disposed { get; private set; }
    }

    private int _t;
    private float[] Frame() => [.. Enumerable.Range(0, AudioFormat.FrameSamples).Select(_ => 0.3f * MathF.Sin(2 * MathF.PI * 200 * _t++ / 48000f))];

    private float[] Run(NoiseStage stage, int frames)
    {
        var all = new List<float>();
        for (int i = 0; i < frames; i++) { float[] f = Frame(); stage.Process(f); all.AddRange(f); }
        return [.. all];
    }

    [Theory]
    [InlineData(NoiseLevel.Off, 0.3f)]
    [InlineData(NoiseLevel.Low, 0.096f)]
    [InlineData(NoiseLevel.Medium, 0.03f)]
    [InlineData(NoiseLevel.High, 0f)]
    public void Strength_decides_how_much_noise_stays(NoiseLevel level, float peak)
    {
        var stage = new NoiseStage(() => new Fake(true)) { Level = level };
        Run(stage, 3);
        Assert.Equal(peak, Run(stage, 10).Max(), 0.002f);
    }

    [Fact]
    public void Kept_voice_is_not_smeared_by_mixing_late_and_early_sound()
    {
        var stage = new NoiseStage(() => new Fake(false)) { Level = NoiseLevel.Low };
        Run(stage, 3);
        Assert.Equal(0.3f, Run(stage, 10).Max(), 0.001f);
    }

    [Fact]
    public void Changing_strength_has_no_click()
    {
        var stage = new NoiseStage(() => new Fake(true)) { Level = NoiseLevel.Off };
        var all = new List<float>();
        foreach (NoiseLevel level in new[] { NoiseLevel.Off, NoiseLevel.High, NoiseLevel.Low, NoiseLevel.Off }) { stage.Level = level; all.AddRange(Run(stage, 5)); }
        Assert.True(Enumerable.Range(1, all.Count - 1).Max(i => Math.Abs(all[i] - all[i - 1])) < 0.02f);
    }

    [Fact]
    public void Works_without_a_suppressor()
    {
        float[] f = Frame(), copy = [.. f];
        new NoiseStage(null) { Level = NoiseLevel.High }.Process(f);
        Assert.Equal(copy, f);
    }

    [Fact]
    public void Off_loads_nothing_and_switching_off_unloads()
    {
        Fake? made = null;
        var stage = new NoiseStage(() => made = new Fake(true)) { Level = NoiseLevel.Off };
        Run(stage, 3);
        Assert.Null(made);
        stage.Level = NoiseLevel.High;
        Run(stage, 3);
        Assert.True(stage.Loaded);
        stage.Level = NoiseLevel.Off;
        Run(stage, 1);
        Assert.False(stage.Loaded);
        Assert.True(made!.Disposed);
    }
}
