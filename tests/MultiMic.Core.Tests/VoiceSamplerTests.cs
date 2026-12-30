using MultiMic.Core;

namespace MultiMic.Core.Tests;

public class VoiceSamplerTests
{
    private readonly VoiceSampler _s = new() { EveryMs = 1000 };
    private readonly List<float[]> _saved = [];

    private void Run(int frames, bool voice, float passed)
    {
        float[] heard = [.. Enumerable.Repeat(voice ? 0.1f : 0f, AudioFormat.FrameSamples)], wet = [.. heard.Select(x => x * passed)];
        for (int i = 0; i < frames; i++) if (_s.Feed(heard, wet, voice) is { } clip) _saved.Add(clip);
    }

    [Fact]
    public void Saves_my_speech_then_rests()
    {
        Run(500, true, 1); Run(100, false, 1);
        Assert.Single(_saved);
        Run(50, true, 1);
        Assert.False(_s.Wants);
        Run(100, false, 1); Run(500, true, 1); Run(100, false, 1);
        Assert.Equal(2, _saved.Count);
    }

    [Theory]
    [InlineData(500, 0, 0)]   // only someone else
    [InlineData(250, 60, 250)] // someone else for a moment in between
    public void Never_saves_a_clip_with_another_voice(int first, int other, int last)
    {
        Run(first, true, other == 0 ? 0.05f : 1); Run(other, true, 0.05f); Run(last, true, 1); Run(100, false, 1);
        Assert.Empty(_saved);
    }

    [Fact]
    public void Ignores_short_words_and_what_was_said_before_a_reset()
    {
        Run(200, true, 1); Run(100, false, 1);
        Run(300, true, 1); _s.Reset(); Run(200, true, 1); Run(100, false, 1);
        Assert.Empty(_saved);
    }
}
