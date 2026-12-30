using MultiMic.Core;

namespace MultiMic.Core.Tests;

public class EchoTests
{
    private const int N = AudioFormat.FrameSamples, Rate = AudioFormat.SampleRate;

    /// <summary>Noise that comes and goes like speech, 0.2 s on and 0.1 s off.</summary>
    private static float[] Speech(int seed, double seconds)
    {
        var r = new Random(seed);
        float last = 0;
        return [.. Enumerable.Range(0, (int)(seconds * Rate)).Select(i => (last = 0.8f * last + 0.2f * (float)(r.NextDouble() - .5)) * (i / 4800 % 3 == 2 ? 0 : 0.6f))];
    }

    private static double Power(float[] x, double from, double to) => x[(int)(from * Rate)..(int)(to * Rate)].Average(v => (double)v * v);

    private static float[] Run(float[] mic, float[] played)
    {
        float[] y = [.. mic];
        var e = new EchoCanceller();
        for (int i = 0; i + N <= y.Length; i += N) e.Process(y.AsSpan(i, N), played.AsSpan(i, N));
        return y;
    }

    [Fact]
    public void Takes_the_speakers_out()
    {
        float[] played = Speech(1, 8), mic = new float[played.Length];
        for (int i = 3000; i < mic.Length; i++) mic[i] = 0.5f * played[i - 3000] + (i > 5000 ? 0.15f * played[i - 5000] : 0);
        Assert.True(Power(Run(mic, played), 4, 8) < Power(mic, 4, 8) / 300); // 25 dB
    }

    [Fact]
    public void Leaves_the_user_alone_with_headphones()
    {
        float[] played = Speech(1, 6), me = Speech(2, 6), y = Run(me, played);
        double off = 0, all = 0;
        for (int i = 2 * Rate; i < 6 * Rate - N; i++) { off += Math.Pow(y[i + N] - me[i], 2); all += me[i] * (double)me[i]; }
        Assert.True(off < all / 100, $"{off / all}");
    }

    [Fact]
    public void Touches_nothing_while_nothing_plays()
    {
        float[] me = Speech(3, 2);
        Assert.Equal(me, Run(me, new float[me.Length]));
    }

    [Fact]
    public void Keeps_the_user_while_both_speak()
    {
        float[] played = Speech(1, 10), me = Speech(2, 10), mic = new float[me.Length];
        for (int i = 3000; i < mic.Length; i++) mic[i] = 0.4f * played[i - 3000] + (i > 5 * Rate ? me[i] : 0);
        float[] y = Run(mic, played);
        double xy = 0, xx = 0, yy = 0;
        for (int i = 6 * Rate; i < 10 * Rate; i++) { xy += me[i - N] * (double)y[i]; xx += me[i - N] * (double)me[i - N]; yy += y[i] * (double)y[i]; }
        Assert.True(xy / Math.Sqrt(xx * yy) > 0.85, $"{xy / Math.Sqrt(xx * yy)}");
    }

    /// <summary>The played sound is told 15 ms later than it was learned: once by a hiccup, once after a restart.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Finds_the_echo_again_at_once(bool restart)
    {
        float[] played = Speech(1, 12), mic = new float[played.Length], told = [.. played];
        for (int i = 3000; i < mic.Length; i++) mic[i] = 0.5f * played[i - 3000] + (i > 5000 ? 0.15f * played[i - 5000] : 0);
        int half = 8 * Rate;
        for (int i = half; i < told.Length; i++) told[i] = played[i - 720];
        float[] y = [.. mic];
        var e = new EchoCanceller();
        for (int i = 0; i + N <= y.Length; i += N)
        {
            if (restart && i == half) { byte[] room = e.Save()!; e = new EchoCanceller(); e.Load(room); }
            e.Process(y.AsSpan(i, N), told.AsSpan(i, N));
        }
        Assert.True(Power(y, 8.6, 11.5) < Power(mic, 8.6, 11.5) / 100, $"{10 * Math.Log10(Power(mic, 8.6, 11.5) / Power(y, 8.6, 11.5)):F0} dB");
    }

    [Fact]
    public void Finds_what_was_played_although_pieces_come_unevenly()
    {
        var sound = new PlayedSound();
        var reader = new PlayedSound.Reader(sound);
        var r = new Random(5);
        double[] late = [.. Enumerable.Range(0, 2000).Select(_ => r.NextDouble() * .004)];
        var frame = new float[N];
        long first = -1, last = -1;
        for (int k = 0; k < 2000; k++)
        {
            sound.Write([.. Enumerable.Range(k * N, N).Select(i => (float)i)], k * .01 + late[k]);
            reader.Read(frame, k * .01 + .005 + late[1999 - k] * .5);
            if (k == 200) first = (long)frame[0] - k * N;
            if (k == 1999) last = (long)frame[0] - k * N;
        }
        Assert.InRange(last - first, -150, 150);
        Assert.InRange(first, -N * 3, 0);
    }
}
