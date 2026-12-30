namespace MultiMic.Core;

/// <summary>
/// 24 to 48 kHz. Drawing straight lines between the samples leaves a mirrored copy of the voice
/// above 12 kHz, which sounds metallic; this filter removes it. Keeps its state between pieces.
/// </summary>
public sealed class Doubler
{
    private const int Side = 16; // samples used on each side
    private static readonly float[] Weights = MakeWeights();
    private readonly float[] _past = new float[2 * Side];

    private static float[] MakeWeights()
    {
        var w = new double[2 * Side];
        for (int i = 0; i < w.Length; i++)
        {
            double x = i - Side + 0.5; // halfway between two samples
            w[i] = Math.Sin(Math.PI * x) / (Math.PI * x) * (0.5 + 0.5 * Math.Cos(Math.PI * x / Side));
        }
        double sum = w.Sum();
        return [.. w.Select(x => (float)(x / sum))];
    }

    public float[] Process(ReadOnlySpan<float> input)
    {
        var all = new float[_past.Length + input.Length];
        _past.CopyTo(all, 0);
        input.CopyTo(all.AsSpan(_past.Length));
        var result = new float[input.Length * 2];
        for (int i = 0; i < input.Length; i++)
        {
            float between = 0;
            for (int k = 0; k < Weights.Length; k++) between += all[i + 1 + k] * Weights[k];
            result[i * 2] = all[i + Side];
            result[i * 2 + 1] = between;
        }
        all.AsSpan(input.Length).CopyTo(_past);
        return result;
    }
}
