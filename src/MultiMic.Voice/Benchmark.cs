using System.Diagnostics;

namespace MultiMic.Voice;

/// <summary>
/// How well one voice is kept and others removed. Files are named "person-..."; those with "test"
/// are mixed, the rest register the person. 16-bit mono WAV, 16 kHz.
/// </summary>
public static class Benchmark
{
    /// <summary>How well short pieces tell each pair of people apart after isolation for the first one.</summary>
    public static int Recognise(string isolatorFolder, string speakerModel, string folder)
    {
        using var speaker = new SpeakerModel(speakerModel);
        var people = Directory.GetFiles(folder, "*.wav").Order().Select(f => (Name: Path.GetFileNameWithoutExtension(f), Sound: Level(Load(f).Samples))).ToList();
        foreach (var me in people)
        {
            float[] sample = me.Sound[..(5 * VoiceIsolator.SampleRate)];
            float[] profile = Profile(speaker, sample);
            foreach (var who in people)
            {
                float[] sound = who.Name == me.Name ? who.Sound[(5 * VoiceIsolator.SampleRate)..] : who.Sound;
                using var isolator = new VoiceIsolator(isolatorFolder, sample, 1);
                List<float> passed = [];
                for (int at = 0; at < sound.Length; at += 320) passed.AddRange(isolator.Process(sound.AsSpan(at, Math.Min(320, sound.Length - at))));
                var line = $"  {me.Name} registered, {who.Name} speaks, {Db(Power([.. passed], 0, passed.Count) / Power(sound, 0, passed.Count)),6:F1} dB passed:";
                foreach (double seconds in new[] { 0.2, 0.25, 0.3, 0.4, 0.5, 0.75, 1 })
                {
                    double[] m = [.. Pieces([.. passed], seconds).Select(p => SpeakerModel.Match(profile, speaker.Describe(p)!)).Order()];
                    line += m.Length < 4 ? $" | {seconds}s -" : $" | {seconds}s {m[m.Length / 20]:F2} {m[m.Length / 2]:F2} {m[^(1 + m.Length / 20)]:F2}";
                }
                Console.WriteLine(line);
            }
        }
        return 0;
    }

    private static float[] Profile(SpeakerModel speaker, float[] sample)
    {
        float[]? sum = null;
        foreach (float[] p in Pieces(sample, 1.5)) { float[] v = speaker.Describe(p)!; sum = sum is null ? v : [.. sum.Zip(v, (x, y) => x + y)]; }
        return SpeakerModel.Unit(sum!);
    }

    /// <summary>Overlapping pieces that are mostly speech.</summary>
    private static IEnumerable<float[]> Pieces(float[] s, double seconds)
    {
        const int block = VoiceIsolator.SampleRate / 50;
        int n = (int)(seconds * VoiceIsolator.SampleRate);
        for (int at = 0; at + n <= s.Length; at += VoiceIsolator.SampleRate / 4)
        {
            float[] piece = s[at..(at + n)];
            if (piece.Chunk(block).Count(c => c.Average(x => (double)x * x) > 1e-4) >= 0.6 * n / block) yield return piece;
        }
    }

    /// <summary>A conversation between me and one other person, with what the guard thought over time.</summary>
    public static int Conversation(string models, string mePath, string otherPath, bool show)
    {
        const int rate = VoiceIsolator.SampleRate;
        float[] me = Level(Load(mePath).Samples), other = Level(Load(otherPath).Samples), pause = new float[rate * 7 / 10];
        // The first 6 s register me; the rest is the conversation.
        (string Who, float[] Sound)[] parts = [("me", me[(6 * rate)..(9 * rate)]), ("", pause), ("other", other[..(4 * rate)]), ("", pause), ("me", me[(9 * rate)..(12 * rate)]),
            ("other", other[(4 * rate)..(7 * rate)]), ("me", me[(6 * rate)..(9 * rate)]), ("", pause), ("other", other[(7 * rate)..(11 * rate)])];
        List<string> notes = [];
        using var isolator = new VoiceIsolator(models, me[..(6 * rate)], 1);
        using var watch = new SpeakerWatch(Path.Combine(models, "speaker.onnx"), me[..(6 * rate)]) { Trace = (m, s, open) => notes.Add($"{m:F2}{(s < 0.7 ? "s" : "")}{(open ? "+" : "-")}") };
        float[] all = [.. parts.SelectMany(p => p.Sound), .. new float[rate / 10]];
        List<float> got = []; List<(int At, int Notes)> marks = [];
        for (int at = 0; at < all.Length; at += 160)
        {
            float[] r = isolator.Process(all.AsSpan(at, Math.Min(160, all.Length - at)));
            watch.Process(r);
            got.AddRange(r);
            marks.Add((got.Count, notes.Count));
        }
        int from = 0;
        foreach (var (who, sound) in parts)
        {
            int to = Math.Min(from + sound.Length, got.Count);
            if (who != "")
            {
                double db = Db(Power([.. got], from, to) / Power(sound, 0, sound.Length));
                int a = marks.First(m => m.At >= from).Notes, b = marks.First(m => m.At >= to).Notes;
                Console.WriteLine($"  {who,-5} {db,6:F1} dB{(show ? "  " + string.Join(" ", notes[a..b]) : "")}");
                if (show && who == "other") // each 100 ms: level in / out
                    Console.WriteLine("        " + string.Join(" ", Enumerable.Range(0, 15).Select(k => $"{Db(Power(sound, k * 1600, (k + 1) * 1600) / 1600):F0}/{Db(Power([.. got], from + k * 1600, from + (k + 1) * 1600) / 1600):F0}")));
            }
            from += sound.Length;
        }
        return 0;
    }

    /// <summary>How much the choice of the 3 registered seconds matters, for one pair.</summary>
    public static int Samples(string modelFolder, string mePath, string otherPath)
    {
        const int rate = VoiceIsolator.SampleRate;
        float[] me = Level(Load(mePath).Samples), other = Level(Load(otherPath).Samples);
        float[] own = me[^(5 * rate)..], theirs = other[^(6 * rate)..];
        for (int at = 0; at + 3 * rate <= me.Length - 5 * rate; at += rate)
        {
            float[] sample = me[at..(at + 3 * rate)];
            using var isolator = new VoiceIsolator(modelFolder, sample, 1);
            double kept = Ratio(isolator, own), left = Ratio(isolator, theirs);
            Console.WriteLine($"  from {at / rate} s: level {Db(Power(sample, 0, sample.Length) / sample.Length),5:F1} dB, own voice {kept,5:F1} dB, other {left,6:F1} dB");
        }
        return 0;

        static double Ratio(VoiceIsolator isolator, float[] sound)
        {
            double sum = 0;
            for (int at = 0; at < sound.Length; at += 320) foreach (float x in isolator.Process(sound.AsSpan(at, Math.Min(320, sound.Length - at)))) sum += x * x;
            return Db(sum / Power(sound, 0, sound.Length));
        }
    }

    /// <summary>Plays two people together and measures how much of each comes out.</summary>
    /// <param name="saveTo">Folder for the mixtures and results, to listen to.</param>
    public static int Mix(string modelFolder, string folder, string saveTo, int threads, int chunkMs)
    {
        const int rate = VoiceIsolator.SampleRate;
        Directory.CreateDirectory(saveTo);
        var files = Directory.GetFiles(folder, "*.wav").Select(f => (Name: Path.GetFileNameWithoutExtension(f), Load(f).Samples)).ToList();
        var people = files.GroupBy(f => f.Name.Split('-')[0]).ToDictionary(g => g.Key, g => (
            Sample: g.Where(f => !f.Name.Contains("test")).SelectMany(f => f.Samples).ToArray(),
            Speech: g.Where(f => f.Name.Contains("test")).SelectMany(f => f.Samples).ToArray()));
        double cpu = 0, worstMs = 0, totalMs = 0, totalSound = 0; int late = 0, chunks = 0;
        List<double> kept = [], leftTogether = [], leftAlone = [], first = [];
        foreach (string me in people.Keys) foreach (string other in people.Keys)
        {
            if (me == other) continue;
            float[] mine = Level(people[me].Speech), theirs = Level(people[other].Speech);
            // Together, then only the other person, then only me.
            int together = Math.Min(Math.Min(mine.Length, theirs.Length), 6 * rate), alone = Math.Min(theirs.Length, 4 * rate), solo = Math.Min(mine.Length, 4 * rate);
            int total = together + alone + solo;
            float[] a = new float[total], b = new float[total];
            mine.AsSpan(0, together).CopyTo(a); mine.AsSpan(0, solo).CopyTo(a.AsSpan(together + alone));
            theirs.AsSpan(0, together).CopyTo(b); theirs.AsSpan(0, alone).CopyTo(b.AsSpan(together));
            float[] mixed = [.. a.Zip(b, (x, y) => (x + y) * 0.7f)];

            using var isolator = new VoiceIsolator(modelFolder, people[me].Sample, threads);
            var result = new List<float>();
            int step = rate * chunkMs / 1000;
            TimeSpan cpuBefore = Process.GetCurrentProcess().TotalProcessorTime;
            for (int at = 0; at < total; at += step)
            {
                var time = Stopwatch.StartNew();
                result.AddRange(isolator.Process(mixed.AsSpan(at, Math.Min(step, total - at))));
                double ms = time.Elapsed.TotalMilliseconds;
                if (at > rate) { worstMs = Math.Max(worstMs, ms); totalMs += ms; chunks++; if (ms > chunkMs) late++; }
            }
            cpu += (Process.GetCurrentProcess().TotalProcessorTime - cpuBefore).TotalMilliseconds;
            totalSound += total;
            float[] o = [.. result, .. new float[total - Math.Min(total, result.Count)]];
            for (int i = 0; i < total; i++) { a[i] *= 0.7f; b[i] *= 0.7f; }

            // Split the output of the overlap into the part that follows me and the part that follows the other.
            (double x, double y, double rest) = Split(o, a, b, rate / 2, together);
            kept.Add(x); leftTogether.Add(y);
            leftAlone.Add(Db(Power(o, together + rate / 4, together + alone) / Power(b, together + rate / 4, together + alone)));
            int start = together + alone;
            first.Add(Late(a, o, start, total));
            Console.WriteLine($"  {me} + {other}: together, own voice {x,5:F1} dB, other {y,6:F1} dB, distortion {rest,6:F1} dB | other alone {leftAlone[^1],6:F1} dB | own voice starts {first[^1],4:F0} ms late");
            Save(Path.Combine(saveTo, $"{me}+{other}-in.wav"), mixed); Save(Path.Combine(saveTo, $"{me}+{other}-out.wav"), o);
        }
        double Median(List<double> l) => l.Order().ElementAt(l.Count / 2);
        using var self = Process.GetCurrentProcess();
        Console.WriteLine($"{Path.GetFileName(modelFolder)}, {threads} thread(s), {chunkMs} ms: median own voice {Median(kept):F1} dB, other while together {Median(leftTogether):F1} dB (worst {leftTogether.Max():F1}), other alone {Median(leftAlone):F1} dB (worst {leftAlone.Max():F1}), own voice starts {Median(first):F0} ms late (worst {first.Max():F0})");
        Console.WriteLine($"  {totalMs / chunks:F1} ms per chunk, worst {worstMs:F1}, late {late}/{chunks}; CPU {cpu / (totalSound / rate * 10):F0}% of one core; RAM {self.WorkingSet64 / 1048576} MB (private {self.PrivateMemorySize64 / 1048576} MB)");
        return 0;
    }

    /// <summary>
    /// How long after I start speaking the result reaches a tenth of my level (-10 dB), beyond the
    /// constant delay of the stream. Measured from the first 20 ms that are clearly speech.
    /// </summary>
    private static double Late(float[] a, float[] o, int from, int to)
    {
        const int block = VoiceIsolator.SampleRate / 50;
        double loud = 0;
        for (int i = from; i + block <= to; i += block) loud = Math.Max(loud, Power(a, i, i + block));
        double wanted = 0, got = 0;
        for (int i = from; i + block <= to; i += block)
        {
            double now = Power(a, i, i + block);
            if (wanted == 0 && now < loud * 0.03) continue;
            if (wanted == 0) wanted = i;
            // Compared over 60 ms so that a small delay does not count as silence.
            got = Power(o, i, Math.Min(to, i + 3 * block)) / Power(a, i, Math.Min(to, i + 3 * block));
            if (got > 0.1) return (i - wanted) * 1000.0 / VoiceIsolator.SampleRate;
        }
        return double.PositiveInfinity;
    }

    private static double Db(double ratio) => 10 * Math.Log10(ratio + 1e-9);
    private static double Power(float[] s, int from, int to) { double sum = 1e-12; for (int i = from; i < to; i++) sum += (double)s[i] * s[i]; return sum; }
    private static float[] Level(float[] s) { float gain = (float)(0.06 / Math.Sqrt(Power(s, 0, s.Length) / s.Length)); return [.. s.Select(x => x * gain)]; }

    /// <summary>Best fit of the output as gain times me plus gain times other, over short stretches of delay.</summary>
    private static (double Mine, double Other, double Distortion) Split(float[] o, float[] a, float[] b, int from, int to)
    {
        (double, double, double) best = default;
        double least = double.MaxValue;
        for (int lag = 0; lag <= 1600; lag++)
        {
            double aa = 1e-9, bb = 1e-9, ab = 0, oa = 0, ob = 0, oo = 0;
            for (int i = from; i < to - 1600; i++)
            {
                double x = a[i], y = b[i], z = o[i + lag];
                aa += x * x; bb += y * y; ab += x * y; oa += z * x; ob += z * y; oo += z * z;
            }
            double det = aa * bb - ab * ab, g = (oa * bb - ob * ab) / det, h = (ob * aa - oa * ab) / det;
            double rest = oo - g * oa - h * ob;
            if (rest < least) { least = rest; best = (Db(g * g), Db(h * h), Db(rest / aa)); }
        }
        return best;
    }

    private static void Save(string path, float[] s)
    {
        using var w = new BinaryWriter(File.Create(path));
        w.Write("RIFF"u8); w.Write(36 + s.Length * 2); w.Write("WAVEfmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1);
        w.Write(VoiceIsolator.SampleRate); w.Write(VoiceIsolator.SampleRate * 2); w.Write((short)2); w.Write((short)16); w.Write("data"u8); w.Write(s.Length * 2);
        foreach (float x in s) w.Write((short)(Math.Clamp(x, -1, 1) * 32767));
    }

    private static (int Rate, float[] Samples) Load(string path)
    {
        byte[] b = File.ReadAllBytes(path);
        int rate = BitConverter.ToInt32(b, 24), at = 12;
        if (BitConverter.ToInt16(b, 22) != 1 || BitConverter.ToInt16(b, 34) != 16) throw new InvalidDataException($"{path}: expected 16-bit mono");
        while (System.Text.Encoding.ASCII.GetString(b, at, 4) != "data") at += 8 + BitConverter.ToInt32(b, at + 4);
        int length = Math.Min(BitConverter.ToInt32(b, at + 4), b.Length - at - 8) / 2;
        var s = new float[length];
        for (int i = 0; i < length; i++) s[i] = BitConverter.ToInt16(b, at + 8 + i * 2) / 32768f;
        return (rate, s);
    }
}
