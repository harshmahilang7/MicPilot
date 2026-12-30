using MultiMic.Core;

namespace MultiMic.Core.Tests;

public class SpeechCutterTests
{
    private readonly SpeechCutter _c = new();
    private readonly List<double> _seconds = [];
    private void Run(int frames, bool voice)
    {
        for (int i = 0; i < frames; i++) if (_c.Feed(new float[AudioFormat.FrameSamples], voice) is { } p) _seconds.Add(p.Length / 48000.0);
    }

    [Fact]
    public void Cuts_at_pauses_but_not_inside_a_sentence()
    {
        Run(300, false); Run(200, true); Run(30, false); Run(100, true); Run(300, false); Run(150, true); Run(100, false);
        Assert.Equal(2, _seconds.Count);
        Assert.InRange(_seconds[0], 3.3, 4.2);
    }

    [Fact]
    public void Drops_clicks_and_limits_the_length()
    {
        Run(10, true); Run(100, false);
        Assert.Empty(_seconds);
        Run(6000, true);
        Assert.All(_seconds, s => Assert.InRange(s, 20, 27.5)); // the model takes 30 s at most
        Assert.Equal(2, _seconds.Count);
    }
}
