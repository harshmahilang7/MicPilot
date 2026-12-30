using MultiMic.Core;

namespace MultiMic.Engine;

/// <summary>
/// Sends known speech through the whole chain as if spoken at a table mic, while the headphone mic
/// is dead, and counts the milliseconds of speech that do not come out.
/// </summary>
public static class CutTest
{
    private const int N = AudioFormat.FrameSamples;

    private sealed class Mic(string id) : IMicSource, IDisposable
    {
        private readonly WebRtcVoiceDetector _detector = new();
        private MicAnalyzer? _analyzer;
        public string Id => id;
        public bool Usable => true;
        public FrameStats Stats { get; private set; }
        public MicBuffer Buffer { get; } = new();
        public void Feed(float[] frame) { Stats = (_analyzer ??= new MicAnalyzer(_detector)).Process(frame); Buffer.Write(frame); }
        public void Dispose() => _detector.Dispose();
    }

    public static int Run(string path, bool noise, bool voiceOnly, double noiseDb)
    {
        byte[] b = File.ReadAllBytes(path);
        var me = new float[b.Length / 4];
        Buffer.BlockCopy(b, 0, me, 0, me.Length * 4);

        var voice = new VoiceStage(v => new VoiceProcess(v)) { On = voiceOnly };
        voice.SetVoice(me[..(6 * AudioFormat.SampleRate)]);
        var pipeline = new VoicePipeline(RnNoise.TryCreate, voice) { };
        pipeline.Noise.Level = noise ? NoiseLevel.Medium : NoiseLevel.Off;
        pipeline.Selector.WornId = "headphones";
        using Mic dead = new("headphones"), table = new("table");
        using var clock = new AudioClock();
        var random = new Random(5);
        float hiss = (float)Math.Pow(10, noiseDb / 20) * 1.73f;

        // Six sentences with pauses of 4 s, as in a conversation.
        List<float[]> parts = [];
        int from = 6 * AudioFormat.SampleRate;
        for (int k = 0; k < 6; k++) { parts.Add(new float[4 * AudioFormat.SampleRate]); int at = from + k * 3 * AudioFormat.SampleRate / 2; parts.Add([.. Enumerable.Range(0, 3 * AudioFormat.SampleRate).Select(i => me[(at + i) % me.Length])]); }
        float[] said = [.. parts.SelectMany(p => p), .. new float[AudioFormat.SampleRate]];
        var got = new float[said.Length];
        for (int f = 0; f < said.Length / N; f++)
        {
            clock.WaitNext();
            var quiet = new float[N];
            var frame = new float[N];
            for (int i = 0; i < N; i++) { quiet[i] = (float)(random.NextDouble() - 0.5) * 6e-5f; frame[i] = said[f * N + i] + (float)(random.NextDouble() * 2 - 1) * hiss; }
            dead.Feed(quiet);
            table.Feed(frame);
            pipeline.ProduceFrame([dead, table], got.AsSpan(f * N, N));
        }
        voice.Stop();

        double[] Power(float[] s) => [.. s.Chunk(N).Select(c => c.Sum(x => (double)x * x) / N)];
        double[] a = Power(said), o = Power(got);
        double loud = a.Order().ElementAt(a.Length * 9 / 10);
        // The delay changes while a mic catches up, so it is found anew around every moment.
        int LagAt(int i) => Enumerable.Range(0, 60).MaxBy(l =>
        {
            double xy = 0, yy = 1e-12;
            for (int k = Math.Max(0, i - 25); k < Math.Min(a.Length - 60, i + 25); k++) { xy += Math.Sqrt(a[k] * o[k + l]); yy += o[k + l]; }
            return xy / Math.Sqrt(yy);
        });
        int lag = LagAt(a.Length / 2);
        double gain = Enumerable.Range(0, a.Length - 60).Where(i => a[i] > loud * 0.3).Select(i => o[i + LagAt(i)] / a[i]).Order().ToList() is { Count: > 0 } g ? g[g.Count / 2] : 1;
        int spoken = 0, start = 0, inside = 0, pieces = 0, run = 0;
        var examples = new List<string>();
        for (int i = 0; i < a.Length - 60; i++)
        {
            bool isStart = i % 700 < 440; // the first 0.4 s of a sentence
            if (a[i] < loud * 0.03) { run = 0; continue; }
            spoken++;
            int l = LagAt(i);
            double best = Math.Max(o[i + l], Math.Max(o[Math.Max(0, i + l - 1)], o[i + l + 1]));
            if (best > a[i] * gain * 0.05) { run = 0; continue; } // 13 dB down counts as cut
            if (isStart) start++; else inside++;
            if (++run == 1) pieces++;
            if (examples.Count < 14) examples.Add($"{i / 100.0:F2}s {10 * Math.Log10(a[i] / loud):F0}->{10 * Math.Log10(best / gain / loud + 1e-9):F0}");
        }
        Log.Write($"cuts: {string.Join(", ", examples)}");
        Log.Write($"noise cancellation {(noise ? "on " : "off")}, only my voice {(voiceOnly ? "on " : "off")}: of {spoken * 10} ms of speech, cut {inside * 10} ms inside and {start * 10} ms at sentence starts, in {pieces} pieces; delay {lag * 10} ms");
        return 0;
    }
}
