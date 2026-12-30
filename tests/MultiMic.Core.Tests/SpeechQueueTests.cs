using MultiMic.Core;

namespace MultiMic.Core.Tests;

public class SpeechQueueTests
{
    private static float[] Tone(double hz, double seconds) => [.. Enumerable.Range(0, (int)(48000 * seconds)).Select(i => 0.3f * MathF.Sin((float)(2 * Math.PI * hz * i / 48000)))];

    private static float[] Play(SpeechQueue q, double speed)
    {
        var all = new List<float>();
        var f = new float[AudioFormat.FrameSamples];
        while (q.Count > 0) { q.Read(f, speed); all.AddRange(f); }
        return [.. all];
    }

    [Fact]
    public void Normal_speed_changes_nothing()
    {
        float[] s = Tone(200, 1);
        var q = new SpeechQueue();
        foreach (float[] part in s.Chunk(777)) q.Add(part);
        Assert.Equal(s, Play(q, 1)[..s.Length]);
    }

    [Fact]
    public void Faster_is_shorter_with_the_same_pitch_and_no_clicks()
    {
        var q = new SpeechQueue();
        q.Add(Tone(200, 2));
        float[] r = Play(q, 1.25);
        Assert.InRange(r.Length / 48000.0, 1.55, 1.7);
        float[] mid = r[9600..57600];
        Assert.InRange(Enumerable.Range(1, mid.Length - 1).Count(i => mid[i - 1] < 0 && mid[i] >= 0), 190, 210); // 200 Hz for 1 s
        Assert.True(Enumerable.Range(1, mid.Length - 1).Max(i => Math.Abs(mid[i] - mid[i - 1])) < 0.02f);
    }

    [Fact]
    public void Slowing_down_keeps_the_pitch_and_the_loudness()
    {
        float[] tone = [.. Enumerable.Range(0, 48000).Select(i => 0.5f * MathF.Sin(2 * MathF.PI * 150 * i / 48000))];
        float[] slow = SpeechQueue.Stretch(tone, 0.75);
        Assert.InRange(slow.Length, 61000, 66000);
        float[] middle = slow[4800..52800];
        int crossings = Enumerable.Range(1, middle.Length - 1).Count(i => middle[i - 1] < 0 && middle[i] >= 0);
        Assert.InRange(crossings, 146, 154);
        Assert.InRange(Math.Sqrt(middle.Average(x => (double)x * x)), 0.33, 0.37);
    }
}
