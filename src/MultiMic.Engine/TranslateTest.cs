using System.Diagnostics;
using MultiMic.Core;
using NAudio.Wave;

namespace MultiMic.Engine;

/// <summary>Speaks recordings into the translation at real speed and times the answer.</summary>
public static class TranslateTest
{
    private static readonly NameList Names = new();

    public static int Run(string folder, string voicePath, string savePath, string[] clips)
    {
        const int n = AudioFormat.FrameSamples;
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        Translator? t = null;
        string own = Path.GetDirectoryName(Settings.DefaultPath)!;
        bool registered = voicePath == "registered"; // the real voice of this user
        float[] me = registered ? VoiceStore.Load(Path.Combine(own, "voice.bin"))! : Read(voicePath);
        using var stage = new TranslateStage(() => t = new Translator(folder, me[..Math.Min(me.Length, 6 * AudioFormat.SampleRate)], registered ? () => new SampleStore(Path.Combine(own, "voice samples")).Newest(4) : null, hindi: Environment.GetEnvironmentVariable("HINDI") == "1") { BeConfident = () => Environment.GetEnvironmentVariable("CONFIDENT") == "1", KnownNames = Names, NamesChanged = () => Log.Write("names: " + string.Join(", ", Names.All.Select(n => $"{n.Key} {n.Value}"))), Learned = new Learned([new("मैं गर जा रहा हूं", "मैं घर जा रहा हूँ।")]), Names = () => Environment.GetEnvironmentVariable("NAMES") ?? "", Timings = s => Log.Write("    " + s) }) { On = true, Report = Log.Write };
        using var clock = new AudioClock();
        var load = Stopwatch.StartNew();
        while (stage.Loading && load.Elapsed.TotalSeconds < 60) { stage.Process(new float[n], false, false); Thread.Sleep(20); }
        Log.Write($"loaded in {load.Elapsed.TotalSeconds:F1} s, failed {stage.Failed}");
        if (stage.Failed) return 1;
        Thread.Sleep(14000); // the short answers are being prepared
        foreach (string p in new[] { "llama-server", "crispasr" }) foreach (Process x in Process.GetProcessesByName(p)) Log.Write($"  {p}: RAM {x.WorkingSet64 / 1048576} MB, private {x.PrivateMemorySize64 / 1048576} MB");

        // As in the app: room noise, the real voice detector, then noise cancellation.
        double room = double.Parse(Environment.GetEnvironmentVariable("ROOM_DB") ?? "-90");
        float hiss = (float)Math.Pow(10, room / 20) * 1.73f;
        var random = new Random(6);
        using var detector = new WebRtcVoiceDetector();
        var analyzer = new MicAnalyzer(detector);
        var noise = new NoiseStage(RnNoise.TryCreate) { Level = NoiseLevel.Medium };
        double low = 0;
        using var file = new WaveFileWriter(savePath, new WaveFormat(AudioFormat.SampleRate, 16, 1));
        foreach (string path in clips)
        {
            float[] s = Read(path);
            int last = 0;
            for (int f = 0; f < s.Length / n; f++) if (Loud(s.AsSpan(f * n, n))) last = f;
            var answer = new List<float>();
            int first = -1, gaps = 0, sounding = 0, quiet = 0;
            for (int f = 0; f < last + 900; f++)
            {
                clock.WaitNext();
                var frame = new float[n];
                if ((f + 1) * n <= s.Length) s.AsSpan(f * n, n).CopyTo(frame);
                for (int i = 0; i < n; i++) { double w = random.NextDouble() * 2 - 1; low += (w - low) * 0.1; frame[i] += (float)(low * 3 + w * 0.3) * hiss; }
                bool speech = analyzer.Process(frame).IsVoice;
                noise.Process(frame);
                stage.Process(frame, speech, false);
                foreach (float x in frame) file.WriteSample(x);
                answer.AddRange(frame);
                bool any = frame.Any(x => x != 0);
                if (any) { if (first < 0) first = f; else if (quiet is > 0 and < 60) gaps++; quiet = 0; sounding++; } else quiet++;
                if (first >= 0 && quiet > 120 && f > last + 50) break;
            }
            Log.Write($"{Path.GetFileName(path)}: spoke {last / 100.0:F1} s; answer began {(first - last) * 10} ms after the end, lasted {sounding / 100.0:F1} s, {gaps} gaps | {t!.LastText}");
            Log.Write($"    heard in the answer: {t.TranscribeAsync([.. answer]).Result}");
        }
        stage.On = false;
        stage.Process(new float[n], false, false);
        Thread.Sleep(1500);
        Log.Write($"off: still running {Process.GetProcessesByName("llama-server").Length + Process.GetProcessesByName("crispasr").Length}");
        if (Environment.GetEnvironmentVariable("QUIET") is { } rest) { Log.Write("quiet"); Thread.Sleep(int.Parse(rest) * 1000); }
        return 0;
    }

    /// <summary>A small meeting from recordings: me and the others in turn. Prints the file.</summary>
    public static int Notes(string folder, string outFolder, string[] clips)
    {
        using var notes = new NoteTaker(outFolder, Path.Combine(outFolder, "waiting"), () => folder);
        notes.StartMeeting();
        for (int i = 0; i < clips.Length; i++) notes.Add(i % 2 == 0 ? "Me" : "Others", Read(clips[i]), DateTime.Now.AddMinutes(i - clips.Length));
        notes.EndMeeting();
        var time = Stopwatch.StartNew();
        while (notes.Finished is null && time.Elapsed.TotalSeconds < 70) Thread.Sleep(100);
        Log.Write($"written after {time.Elapsed.TotalSeconds:F1} s");
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        if (notes.Finished is { } file) Console.WriteLine(File.ReadAllText(file));
        Thread.Sleep(1000);
        Log.Write($"still running {Process.GetProcessesByName("llama-server").Length}");
        return 0;
    }

    private static bool Loud(ReadOnlySpan<float> f) { float sum = 0; foreach (float x in f) sum += x * x; return sum / f.Length > 2e-5f; }

    private static float[] Read(string path)
    {
        using var reader = new MediaFoundationReader(path);
        ISampleProvider p = reader.ToSampleProvider();
        int rate = p.WaveFormat.SampleRate;
        var all = new List<float>();
        var b = new float[rate];
        for (int r; (r = p.Read(b, 0, b.Length)) > 0;) all.AddRange(b.AsSpan(0, r));
        var result = new float[(int)((long)all.Count * AudioFormat.SampleRate / rate)];
        for (int i = 0; i < result.Length; i++) { double at = i * (double)rate / AudioFormat.SampleRate; int k = (int)at; result[i] = all[k] + (all[Math.Min(k + 1, all.Count - 1)] - all[k]) * (float)(at - k); }
        float peak = result.Max(Math.Abs);
        return [.. result.Select(x => x * 0.4f / peak)];
    }
}
