using MultiMic.Core;

namespace MultiMic.Core.Tests;

public class DoublerTests
{
    [Theory]
    [InlineData(200)]
    [InlineData(5000)]
    [InlineData(9000)]
    public void Leaves_no_mirrored_copy(double hz)
    {
        float[] tone = [.. Enumerable.Range(0, 24000).Select(i => (float)(0.5 * Math.Sin(2 * Math.PI * hz * i / 24000)))];
        var doubler = new Doubler();
        float[] result = [.. doubler.Process(tone.AsSpan(0, 7001)), .. doubler.Process(tone.AsSpan(7001))]; // pieces join without a click
        Assert.Equal(48000, result.Length);
        Assert.InRange(Level(result, hz), 0.48, 0.52);
        Assert.InRange(Level(result, 24000 - hz), 0, 0.005); // 40 dB down
    }

    private static double Level(float[] x, double hz)
    {
        double re = 0, im = 0;
        for (int i = 2400; i < 45600; i++) { double a = 2 * Math.PI * hz * i / 48000; re += x[i] * Math.Cos(a); im += x[i] * Math.Sin(a); }
        return 2 * Math.Sqrt(re * re + im * im) / 43200;
    }
}
