using System.Diagnostics;
using MultiMic.Core;

namespace MultiMic.Engine;

/// <summary>Registers one person from a recording and plays them with another, at real speed.</summary>
public static class VoiceTest
{
    private const int N = AudioFormat.FrameSamples;

    /// <summary>Raw 48 kHz mono float files.</summary>
    public static int Run(string mePath, string otherPath)
    {
        _ = Others.Count;
        float[] me = Load(mePath), other = Load(otherPath);
        float[]? saved = null;
        var stage = new VoiceStage(v => new VoiceProcess(v));
        stage.Registered += v => saved = v;
        using var clock = new AudioClock();

        stage.Register();
        int t = 0;
        while (stage.Step is VoiceStep.Recording or VoiceStep.Checking && t < 4000) Play(t++, me, null);
        Log.Write($"Registration: {stage.Step} after {t / 100.0:F1} s");
        if (saved is null) return 1;

        stage.On = true;
        var ready = Stopwatch.StartNew();
        while (Play(t++, me, null).Out < 1e-6 && ready.Elapsed.TotalSeconds < 10) { }
        Log.Write($"Turned on: voice back after {ready.ElapsedMilliseconds} ms");
        Measure("only me", me, null, 500);
        Measure("both together", me, other, 500);
        Measure("only the other", null, other, 500, skip: 0);
        Pause();
        Measure("me after other", me, null, 150, skip: 0);
        Pause();
        Measure("other again", null, other, 300, skip: 0);
        Pause();
        Measure("me, longer", me, null, 500);

        Process helper = Helper()!;
        Log.Write($"Its RAM: {helper.WorkingSet64 / 1048576} MB (private {helper.PrivateMemorySize64 / 1048576} MB)");
        helper.Kill();
        var back = Stopwatch.StartNew();
        Thread.Sleep(50);
        while (Play(t++, me, null).Out < 1e-6 && back.Elapsed.TotalSeconds < 10) { }
        Log.Write($"Killed: voice back after {back.ElapsedMilliseconds} ms, failed flag {stage.Failed}");

        stage.On = false;
        for (int i = 0; i < 100; i++) Play(t++, me, null);
        Log.Write($"Turned off: helper running: {Helper() is not null}");
        return 0;

        (double In, double Out, float[] Frame, float[] Mixed) Play(int at, float[]? a, float[]? b)
        {
            clock.WaitNext();
            var frame = new float[N];
            for (int i = 0; i < N; i++) frame[i] = ((a?[(at * N + i) % a.Length] ?? 0) + (b?[(at * N + i) % b.Length] ?? 0)) * 0.7f;
            float[] mixed = [.. frame];
            double power = mixed.Average(x => (double)x * x);
            stage.Process(frame, power > 1e-5);
            return (power, frame.Average(x => (double)x * x), frame, mixed);
        }

        void Pause() { for (int i = 0; i < 80; i++) Play(t++, null, null); }

        void Measure(string name, float[]? a, float[]? b, int frames, int skip = 30)
        {
            using Process? p = Helper();
            TimeSpan cpu = p?.TotalProcessorTime ?? default;
            for (int i = 0; i < skip; i++) Play(t++, a, b);
            double input = 0, output = 0; int flagged = 0, voiced = 0;
            List<float> sent = [], got = [];
            int silent = 0;
            for (int i = 0; i < frames; i++)
            {
                var r = Play(t++, a, b);
                input += r.In; output += r.Out; sent.AddRange(r.Mixed); got.AddRange(r.Frame);
                if (r.In > 1e-4 && r.Out < r.In * 0.01) silent++;
                if (r.In > 1e-5) { voiced++; if (stage.OtherVoice) flagged++; }
            }
            p?.Refresh();
            double best = 0; int lagBest = 0;
            for (int lag = 0; lag < 9600; lag += 8)
            {
                double xy = 0;
                for (int i = 0; i < sent.Count - 9600; i += 7) xy += sent[i] * got[i + lag];
                if (xy > best) { best = xy; lagBest = lag; }
            }
            Log.Write($"{name,-15}: {10 * Math.Log10(output / input + 1e-9),6:F1} dB, silenced {silent * 10,4} ms, seen as someone else {100.0 * flagged / Math.Max(1, voiced),3:F0}%, delay {lagBest / 48.0:F0} ms, CPU {((p?.TotalProcessorTime ?? default) - cpu).TotalMilliseconds / (frames + skip) / 10 * 100:F0}% of one core");
        }
    }

    /// <summary>A day in short: me alone, both, the other alone. Prints which parts would be saved.</summary>
    public static int Samples(string mePath, string otherPath)
    {
        float[] me = Load(mePath), other = Load(otherPath);
        var stage = new VoiceStage(v => new VoiceProcess(v), new VoiceSampler { EveryMs = 1000 });
        string part = "";
        stage.Sampled += clip => Log.Write($"  saved {clip.Length / 48000.0:F1} s during \"{part}\"");
        stage.SetVoice(me[..(6 * AudioFormat.SampleRate)]);
        stage.Collecting = true;
        using var clock = new AudioClock();
        foreach (var (name, a, b) in new (string, float[]?, float[]?)[] { ("me", me, null), ("other", null, other), ("both", me, other), ("other", null, other), ("me", me, null) })
        {
            part = name;
            Log.Write(name);
            for (int f = 0; f < 1100; f++)
            {
                clock.WaitNext();
                var frame = new float[N];
                if (f < 1000) for (int i = 0; i < N; i++) { int at = (f + 300) * N + i; frame[i] = ((a?[at % a.Length] ?? 0) + (b?[at % b.Length] ?? 0)) * 0.7f; }
                stage.Process(frame, frame.Average(x => (double)x * x) > 1e-5);
            }
        }
        stage.Stop();
        return 0;
    }

    private static readonly HashSet<int> Others = [.. Process.GetProcessesByName("MultiMic.Voice").Select(p => p.Id)];
    private static Process? Helper() => Process.GetProcessesByName("MultiMic.Voice").FirstOrDefault(p => !Others.Contains(p.Id));

    private static float[] Load(string path)
    {
        byte[] b = File.ReadAllBytes(path);
        var s = new float[b.Length / 4];
        Buffer.BlockCopy(b, 0, s, 0, s.Length * 4);
        return s;
    }
}
