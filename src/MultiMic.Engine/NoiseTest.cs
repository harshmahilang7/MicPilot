using System.Diagnostics;
using MultiMic.Core;
using NAudio.Wave;

namespace MultiMic.Engine;

/// <summary>Mixes known speech with fan-like noise and measures what each strength leaves of both.</summary>
public static class NoiseTest
{
    public static int Run(string speechWav)
    {
        using var reader = new WaveFileReader(speechWav);
        if (reader.WaveFormat is not { SampleRate: AudioFormat.SampleRate, Channels: 1, BitsPerSample: 16 }) return 1;
        byte[] bytes = new byte[reader.Length];
        reader.ReadExactly(bytes);
        const int n = AudioFormat.FrameSamples;
        float[] speech = new float[bytes.Length / 2 / n * n];
        for (int i = 0; i < speech.Length; i++) speech[i] = BitConverter.ToInt16(bytes, i * 2) / 32768f * 0.5f;

        // Fan: rumbling low-pass noise plus a little hiss and a motor hum.
        var random = new Random(1);
        float[] fan = new float[speech.Length];
        double low = 0;
        for (int i = 0; i < fan.Length; i++)
        {
            double white = random.NextDouble() * 2 - 1;
            low += (white - low) * 0.05;
            fan[i] = (float)(low * 0.12 + white * 0.004 + 0.004 * Math.Sin(2 * Math.PI * 120 * i / AudioFormat.SampleRate));
        }

        bool[] talking = [.. speech.Chunk(n).Select(f => f.Average(x => x * x) > 1e-5)];
        foreach (NoiseLevel level in Enum.GetValues<NoiseLevel>())
        {
            var stage = new NoiseStage(RnNoise.TryCreate) { Level = level };
            float[] result = new float[speech.Length];
            var time = Stopwatch.StartNew();
            for (int at = 0; at < result.Length; at += n)
            {
                Span<float> f = result.AsSpan(at, n);
                for (int i = 0; i < n; i++) f[i] = speech[at + i] + fan[at + i];
                stage.Process(f);
            }
            double cost = time.Elapsed.TotalMilliseconds / (result.Length / (double)AudioFormat.SampleRate * 10);

            double noiseIn = 0, noiseOut = 0;
            for (int f = 150; f < talking.Length; f++) // after 1.5 s of settling, well inside pauses
                if (!talking.AsSpan(Math.Max(0, f - 20), Math.Min(21, talking.Length - Math.Max(0, f - 20))).Contains(true))
                    for (int i = 0; i < n; i++) { noiseIn += Math.Pow(fan[f * n + i], 2); noiseOut += Math.Pow(result[f * n + i], 2); }

            int lagBest = 0;
            double match = 0;
            for (int lag = 0; lag <= 960; lag += 4)
            {
                double xy = 0, xx = 0, yy = 0;
                for (int i = 72000; i < speech.Length - 960; i += 2) { double x = speech[i], y = result[i + lag]; xy += x * y; xx += x * x; yy += y * y; }
                double m = xy / Math.Sqrt(xx * yy);
                if (m > match) { match = m; lagBest = lag; }
            }
            Log.Write($"{level,-6}: noise in pauses {10 * Math.Log10(noiseOut / noiseIn),6:F1} dB, voice match {match:P1}, added delay {lagBest / 48.0:F1} ms, CPU {cost:F2}% of one core");
        }
        return 0;
    }

    /// <summary>
    /// How often speech is cut when the mic is quiet. Raw 48 kHz float speech over a little room
    /// noise, at several levels; the ratio of voice to noise stays the same.
    /// </summary>
    public static int Levels(string[] files)
    {
        const int n = AudioFormat.FrameSamples;
        foreach (float db in new[] { -20f, -30f, -40f, -50f, -60f })
        {
            int cut = 0, spoken = 0, longest = 0;
            double lost = 0;
            foreach (string file in files)
            {
                byte[] b = File.ReadAllBytes(file);
                var s = new float[b.Length / 4 / n * n];
                Buffer.BlockCopy(b, 0, s, 0, s.Length * 4);
                double rms = Math.Sqrt(s.Average(x => (double)x * x));
                float gain = (float)(Math.Pow(10, db / 20) / rms);
                var random = new Random(2);
                using RnNoise rn = RnNoise.TryCreate()!;
                var stage = new NoiseStage(() => rn) { Level = NoiseLevel.Medium };
                double[] before = new double[s.Length / n], after = new double[s.Length / n];
                for (int f = 0; f < before.Length; f++)
                {
                    var x = new float[n];
                    for (int i = 0; i < n; i++) { float v = s[f * n + i] * gain; before[f] += v * v; x[i] = v + (float)(random.NextDouble() - 0.5) * gain * (float)rms * 0.05f; }
                    stage.Process(x);
                    after[f] = x.Sum(v => (double)v * v);
                }
                double loud = before.Order().ElementAt(before.Length * 9 / 10);
                int run = 0;
                for (int f = 50; f < before.Length - 1; f++)
                {
                    if (before[f] < loud * 0.02) { run = 0; continue; }
                    spoken++;
                    double ratio = after[f + 1] / before[f];
                    if (ratio < 0.1) { cut++; longest = Math.Max(longest, ++run); } else run = 0;
                }
                lost += 10 * Math.Log10(after.Skip(50).Sum() / before.Skip(50).Sum()) / files.Length;
            }
            Log.Write($"voice at {db} dB: {100.0 * cut / spoken:F1}% of speech cut by 10 dB or more, longest {longest * 10} ms, overall {lost:F1} dB");
        }
        return 0;
    }
}
