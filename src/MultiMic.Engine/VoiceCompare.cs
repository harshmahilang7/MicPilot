using MultiMic.Core;

namespace MultiMic.Engine;

public sealed partial class Translator
{
    /// <summary>Test: the search for a better sample, on a copy, so that nothing of the user changes.</summary>
    public static int TestImprove(string folder, string copy)
    {
        string own = Path.GetDirectoryName(Settings.DefaultPath)!;
        File.Copy(Path.Combine(own, "voice.bin.ai"), copy, overwrite: true);
        using var t = new Translator(folder, VoiceStore.Load(Path.Combine(own, "voice.bin"))!, null, copy) { NewSamples = () => new SampleStore(Path.Combine(own, "voice samples")).Named(40), KnownNames = new NameList(), Timings = Log.Write };
        t._lately.AddRange(["अर्जुन क्या कर रहा है?", "राहुल ने फाइल भेजी क्या", "भाई, सिस्टम अपडेट की वेबसाइट खोलो", "मैं घर जा रहा हूँ", "कल दिल्ली में मीटिंग है"]);
        for (int i = 0; i < 1000 && !t.Failed && !t._improved; i++) Thread.Sleep(100);
        Log.Write("names: " + string.Join(", ", t.KnownNames.All.Keys));
        Log.Write($"finished {t._improved}, changed {!File.ReadAllBytes(copy).SequenceEqual(File.ReadAllBytes(Path.Combine(own, "voice.bin.ai")))}, tried {(File.Exists(copy + ".tried") ? File.ReadAllLines(copy + ".tried").Length : 0)}");
        return 0;
    }

    /// <summary>Test: what is understood of the user's clips, clean and in a noisy room, with each strength of noise cancellation.</summary>
    public static int TestHearing(string folder, string output)
    {
        string own = Path.GetDirectoryName(Settings.DefaultPath)!;
        var gemma = Gemma.Acquire(folder);
        gemma.ReadyAsync.Wait();
        var lines = new List<string>();
        var random = new Random(4);
        var total = new Dictionary<string, List<double>>();
        var time = System.Diagnostics.Stopwatch.StartNew();
        foreach (var (name, clip) in new SampleStore(Path.Combine(own, "voice samples")).Named(14))
        {
            if (time.Elapsed.TotalSeconds > 55) break;
            string Ask(float[] x) => gemma.AskAsync(x.Length < 8 * AudioFormat.SampleRate ? SpeechQueue.Stretch(x, 0.75) : x, "", CancellationToken.None, 200, Hear).Result.ReplaceLineEndings(" ").Trim();
            string truth = Ask(clip);
            lines.Add($"-- {clip.Length / 48000.0:F1} s: {truth}");
            foreach (double snr in new[] { 99.0, 15 })
            {
                double power = clip.Average(x => (double)x * x) * 2, low = 0;
                float hiss = (float)Math.Sqrt(power * Math.Pow(10, -snr / 10));
                float[] noisy = snr > 90 ? clip : [.. clip.Select(x => { double w = random.NextDouble() * 2 - 1; low += (w - low) * 0.1; return x + (float)(low * 4 + w * 0.3) * hiss; })];
                foreach (NoiseLevel level in new[] { NoiseLevel.Off, NoiseLevel.Low, NoiseLevel.High })
                {
                    if (snr > 90 && level == NoiseLevel.Off) continue;
                    string heard = Ask(Clean(noisy, level));
                    double same = MultiMic.Core.Learned.Alike(MultiMic.Core.Learned.Plain(truth), MultiMic.Core.Learned.Plain(heard));
                    string key = $"{(snr > 90 ? "quiet" : "noisy")} {level}";
                    if (!total.TryGetValue(key, out var all)) total[key] = all = [];
                    all.Add(same);
                    lines.Add($"   {key,-11} {same:F2} {heard}");
                }
            }
        }
        foreach (var (key, all) in total) lines.Add($"{key}: {all.Average():F3} over {all.Count}, worst {all.Min():F2}");
        File.WriteAllLines(output, lines);
        Gemma.Release();
        return 0;
    }

    /// <summary>Test: speaks the same sentences from several samples of the user's voice, cleaned more or less.</summary>
    public static int CompareVoices(string folder, string output)
    {
        string own = Path.GetDirectoryName(Settings.DefaultPath)!;
        float[] registered = VoiceStore.Load(Path.Combine(own, "voice.bin"))!;
        float[][] recordings = [registered, .. new SampleStore(Path.Combine(own, "voice samples")).Newest(6)];
        Directory.CreateDirectory(Path.Combine(output, "mine"));
        Directory.CreateDirectory(Path.Combine(output, "spoken"));
        void Save(string name, float[] x) { var raw = new byte[x.Length * 4]; Buffer.BlockCopy(x, 0, raw, 0, raw.Length); File.WriteAllBytes(Path.Combine(output, name + ".f32"), raw); }
        for (int i = 0; i < recordings.Length; i++) Save($"mine/{i}", recordings[i]);

        using var t = new Translator(folder, registered, null, Path.Combine(own, "voice.bin.ai"));
        while (!t.Ready && !t.Failed) Thread.Sleep(100);
        t._stop.CancelAfter(60_000);
        string[] sentences = ["I will send you the file tomorrow, after the meeting.", "Can you hear me clearly now?", "That is a very good idea, let us do it this week."];
        try { Speak().GetAwaiter().GetResult(); } catch (OperationCanceledException) { Log.Write("out of time"); }
        return 0;

        async Task Speak()
        {
            await One("now", t._voiceName);
            for (int r = 0; r < recordings.Length; r++)
            {
                float[]? sample = Samples(recordings[r]).FirstOrDefault();
                if (sample is null) continue;
                string words = (await t._gemma.AskAsync(sample, "", t._stop.Token, 200, HearLatin)).ReplaceLineEndings(" ").Trim();
                foreach (NoiseLevel level in new[] { NoiseLevel.Off, NoiseLevel.High })
                {
                    string name = $"r{r}-{level}";
                    File.WriteAllBytes(Path.Combine(t._voices, name + ".wav"), ModelProcess.Wav(ModelProcess.Down(Clean(sample, level), 2), 24000));
                    File.WriteAllText(Path.Combine(t._voices, name + ".txt"), words);
                    await One(name, name);
                }
            }
        }

        async Task One(string label, string voice)
        {
            string before = t._voiceName;
            t._voiceName = voice;
            var all = new List<float>();
            double right = 0;
            foreach (string s in sentences)
            {
                var sound = new List<float>();
                await t.SpeakAsync(s, sound.AddRange, t._stop.Token);
                right += SameWords.Score(s, await t.HeardAsync([.. sound])) / sentences.Length;
                all.AddRange(sound);
            }
            t._voiceName = before;
            Save($"spoken/{label}", [.. all]);
            Log.Write($"{label}: words right {right:P0}, {SpeechStyle.Measure([.. all])}, {all.Count / 48000.0:F1} s");
        }
    }
}
