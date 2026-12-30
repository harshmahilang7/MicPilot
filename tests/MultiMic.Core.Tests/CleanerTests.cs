using MultiMic.Core;

namespace MultiMic.Core.Tests;

public class CleanerTests
{
    private static Clip Of(int i, double? score) => new($"normal {i} pitch 130 Hz moves 1.wav", 10, score);

    [Fact]
    public void Only_useless_clips_go_while_there_is_room()
    {
        Clip[] clips = [Of(1, 0), Of(2, 0.8), Of(3, null), new("my own recording.wav", 10, 0)];
        Assert.Equal([clips[0].Name], Cleaner.Worthless(clips, 0));
        Assert.Equal([clips[0].Name], Cleaner.Worthless(clips, 1000));
    }

    [Fact]
    public void Near_the_limit_the_worst_go_first_and_the_best_stay()
    {
        Clip[] clips = [.. Enumerable.Range(1, 90).Select(i => Of(i, i / 100.0)), Of(91, null)];
        string[] gone = Cleaner.Worthless(clips, 1000);
        Assert.Equal(31, gone.Length); // down to 600 of 1000
        Assert.Equal(clips[0].Name, gone[0]);
        Assert.DoesNotContain(clips[89].Name, gone);
        Assert.DoesNotContain(clips[90].Name, gone);
        Assert.Equal(70, Cleaner.Worthless(clips, 100).Length); // the 20 best stay whatever the limit
    }
}
