using MultiMic.Core;

namespace MultiMic.Engine;

/// <summary>Real speech in a made-up room: how much echo stays, and what happens to the user's own voice.</summary>
public static class EchoTest
{
    public static int Run(string clips)
    {
        float[] Clip(string n) { float[] x = NotesTest.Read(Path.Combine(clips, n + ".wav")); float p = x.Max(Math.Abs); return [.. x.Select(v => v * .4f / p)]; }
        float[] far = [.. Clip("1"), .. Clip("6"), .. Clip("8"), .. Clip("10")], me = [.. Clip("14"), .. Clip("12")];
        const int s = AudioFormat.SampleRate;
        foreach (var (name, delay, room, loud, drift, bend) in new[] { ("desk speakers", 45, 120, .35f, 0.0, 0f), ("loud, large room", 70, 250, .9f, 0.0, 0f), ("other clock", 45, 150, .5f, 4e-5, 0f), ("cheap speakers", 60, 150, .6f, 2e-5, .5f), ("Bluetooth speaker", 230, 150, .5f, 0.0, 0f), ("quiet", 25, 150, .15f, 1e-5, 0f), ("headphones", 0, 0, 0f, 0.0, 0f) })
        {
            int length = 32 * s;
            var random = new Random(3);
            float[] path = new float[(delay + room) * s / 1000 + 1];
            path[delay * s / 1000] = 1;
            for (int i = delay * s / 1000 + 40; i < path.Length; i++) path[i] = (float)((random.NextDouble() - .5) * .25 * Math.Exp(-6.9 * (i - delay * s / 1000) / (room * s / 1000.0)));
            var played = new float[length];
            for (int i = 0; i < length; i++) played[i] = far[i % far.Length] * (name == "quiet" ? .12f : 1);
            // Through the speakers, at the speed of their own clock, then through the room.
            var spoken = new float[length];
            for (int i = 0; i < length; i++) { double at = i * (1 + drift); int k = (int)at; if (k + 1 < length) { float v = played[k] + (played[k + 1] - played[k]) * (float)(at - k); spoken[i] = bend > 0 ? MathF.Tanh(v * (1 + 4 * bend)) / (1 + 4 * bend) * 1.6f : v; } }
            float[] echo = loud > 0 ? Convolve(spoken, path, loud) : new float[length];
            var mine = new float[length];
            for (int i = 14 * s; i < length; i++) if (i < 20 * s || i > 26 * s) mine[i] = me[(i - 14 * s) % me.Length] * .7f; // 0-14 echo alone, 14-20 both, 20-26 echo alone, 26-32 me alone
            for (int i = 26 * s; i < length; i++) { played[i] = 0; echo[i] = i < 26.4 * s ? echo[i] : 0; }
            var mic = new float[length];
            for (int i = 0; i < length; i++) mic[i] = echo[i] + mine[i] + (float)(random.NextDouble() - .5) * (name == "quiet" ? .0002f : .002f);
            float[] raw = [.. mic];
            var canceller = new EchoCanceller();
            var time = System.Diagnostics.Stopwatch.StartNew();
            // What counts as a voice: before, after cancelling, and with the knowledge that only the speakers are heard.
            using var d1 = new WebRtcVoiceDetector(); using var d2 = new WebRtcVoiceDetector();
            MicAnalyzer v1 = new(d1), v2 = new(d2);
            int[] n = new int[4], before = new int[4], after = new int[4], last = new int[4];
            for (int i = 0; i + 480 <= length; i += 480)
            {
                bool was = v1.Process(mic.AsSpan(i, 480)).IsVoice;
                canceller.Process(mic.AsSpan(i, 480), played.AsSpan(i, 480));
                bool now = v2.Process(mic.AsSpan(i, 480)).IsVoice;
                double at = i / (double)s;
                int part = at is > 2 and < 14 or > 20.5 and < 26 ? 0 : at is > 14.2 and < 20 ? 1 : at > 26.6 ? 2 : 3;
                n[part]++; if (was) before[part]++; if (now) after[part]++; if (now && !canceller.OnlySpeakers) last[part]++;
            }
            string Voice(int p) => $"{100 * before[p] / n[p]}>{100 * after[p] / n[p]}>{100 * last[p] / n[p]} %";
            double Db(float[] x, double a, double b) => 10 * Math.Log10(x[(int)(a * s)..(int)(b * s)].Average(v => (double)v * v) + 1e-12);
            // Own voice: how well the result fits it, 10 ms later.
            (double Fit, double Level) Own(double a, double b)
            {
                double xy = 0, xx = 0, yy = 0;
                for (int i = (int)(a * s); i < (int)(b * s); i++) { double x = mine[i - 480], y = mic[i]; xy += x * y; xx += x * x; yy += y * y; }
                return (xy / Math.Sqrt(xx * yy + 1e-12), 10 * Math.Log10(yy / xx));
            }
            var both = Own(14.2, 20);
            double plainFit; { double xy = 0, xx = 0, yy = 0; for (int i = (int)(14.2 * s); i < 20 * s; i++) { double x = mine[i], y = raw[i]; xy += x * y; xx += x * x; yy += y * y; } plainFit = xy / Math.Sqrt(xx * yy); }
            Log.Write($"{name,-18} echo less by: first second {Db(raw, 0, 1) - Db(mic, 0, 1):F0} dB, then {Db(raw, 3, 14) - Db(mic, 3, 14):F0} dB, after both {Db(raw, 21, 26) - Db(mic, 21, 26):F0} dB | both speak: my voice fits {both.Fit:F2} (before {plainFit:F2}), level {both.Level:+0.0;-0.0} dB | taken for a voice: echo alone {Voice(0)}, both {Voice(1)}, me {Voice(2)} | me alone: {Own(27.5, 31.9).Level:+0.0;-0.0} dB | hears {canceller.Echo:F2} | {time.ElapsedMilliseconds / 320.0:F1} % of a core");
        }
        return 0;
    }

    /// <summary>Ten minutes in which everything keeps changing: it may never get louder than the microphone was, nor go mad.</summary>
    public static int Endless(string clips)
    {
        float[] Clip(string n) { float[] x = NotesTest.Read(Path.Combine(clips, n + ".wav")); float p = x.Max(Math.Abs); return [.. x.Select(v => v * .4f / p)]; }
        float[] far = [.. Clip("1"), .. Clip("6"), .. Clip("8"), .. Clip("10"), .. Clip("3")], me = [.. Clip("14"), .. Clip("12"), .. Clip("18")];
        var r = new Random(11);
        var e = new EchoCanceller();
        float[] mic = new float[480], told = new float[480];
        double gain = .4, at = 0, drift = 0, echoIn = 0, echoOut = 0, worst = 0, meIn = 0, meOut = 0;
        int skip = 0, louder = 0, events = 0; bool plays = true, speaks = false, phones = false; double inPart = 0, outPart = 0, lastIn = 0, lastOut = 0;
        for (int f = 0; f < 60_000; f++)
        {
            if (r.Next(400) == 0) { events++; switch (r.Next(6)) { case 0: skip += r.Next(-1400, 1400); if (Math.Abs(skip) > 1800) skip = 0; break; case 1: gain = .1 + r.NextDouble() * .8; break; case 2: plays = !plays; break; case 3: speaks = !speaks; break; case 4: phones = !phones && r.Next(3) == 0; break; case 5: drift = (r.NextDouble() - .5) * 1e-4; break; } }
            double x2 = 0, y2 = 0;
            for (int i = 0; i < 480; i++)
            {
                int n = f * 480 + i; at += drift;
                float P(double t) { if (!plays || t < 0) return 0; long k = (long)t; float a = far[k % far.Length], b = far[(k + 1) % far.Length]; return a + (b - a) * (float)(t - k); }
                told[i] = P(n + skip);
                double back = n - 2000 + at;
                float echo = phones ? 0 : (float)gain * (P(back) + .3f * P(back - 700) - .2f * P(back - 1900) + .1f * P(back - 4100));
                mic[i] = echo + (speaks ? me[n % me.Length] * .6f : 0) + (float)(r.NextDouble() - .5) * .001f;
                x2 += mic[i] * (double)mic[i];
            }
            e.Process(mic, told);
            foreach (float v in mic) { if (!float.IsFinite(v)) { Log.Write($"broken at {f / 100.0:F1} s"); return 1; } y2 += v * (double)v; }
            inPart += x2; outPart += y2;
            if (plays && !speaks && !phones) { echoIn += x2; echoOut += y2; } else if (speaks && !plays) { meIn += x2; meOut += y2; }
            if (f % 6000 == 5999) { Log.Write($"  minute {f / 6000 + 1}: echo less by {10 * Math.Log10((echoIn - lastIn + 1e-9) / (echoOut - lastOut + 1e-9)):F0} dB, {e.State} hears {e.Echo:F2}"); (lastIn, lastOut) = (echoIn, echoOut); }
            if (f % 20 == 19) { double more = 10 * Math.Log10((outPart + 1e-4) / (inPart + 1e-4)); worst = Math.Max(worst, more); if (more > 3) louder++; inPart = outPart = 0; }
        }
        Log.Write($"10 minutes, {events} changes: echo less by {10 * Math.Log10(echoIn / echoOut):F0} dB over all of it, my voice alone {10 * Math.Log10(meOut / meIn):+0.0;-0.0} dB, louder than the mic {louder} times (worst {worst:F1} dB), never broken");
        return 0;
    }

    /// <summary>What goes wrong in real life: for each, how much of the speakers the others hear just afterwards.</summary>
    public static int Trouble(string clips, bool show = false)
    {
        float[] Clip(string n) { float[] x = NotesTest.Read(Path.Combine(clips, n + ".wav")); float p = x.Max(Math.Abs); return [.. x.Select(v => v * .4f / p)]; }
        float[] far = [.. Clip("1"), .. Clip("6"), .. Clip("8"), .. Clip("10")], me = [.. Clip("14"), .. Clip("12")];
        const int s = AudioFormat.SampleRate, length = 24 * s, at = 12 * s;
        var random = new Random(3);
        float[] Room(int delay, int size) { var h = new float[(delay + size) * s / 1000 + 1]; h[delay * s / 1000] = 1; for (int i = delay * s / 1000 + 40; i < h.Length; i++) h[i] = (float)((random.NextDouble() - .5) * .25 * Math.Exp(-6.9 * (i - delay * s / 1000) / (size * s / 1000.0))); return h; }
        float[] desk = Room(40, 150), moved = Room(43, 150);
        foreach (string what in new[] { "first time ever", "nothing special", "sound skips 10 ms", "sound skips 30 ms back", "twice as loud", "speakers moved", "pause of 5 s", "new call (all starts anew)", "speakers to headphones" })
        {
            var played = new float[length];
            for (int i = 0; i < length; i++) played[i] = far[i % far.Length];
            if (what == "pause of 5 s") Array.Clear(played, at - 5 * s, 5 * s);
            float[] heard = Convolve(played, desk, .5f);
            if (what == "speakers moved") Array.Copy(Convolve(played, moved, .5f), at, heard, at, length - at);
            if (what == "twice as loud") for (int i = at; i < length; i++) heard[i] *= 2;
            if (what == "speakers to headphones") Array.Clear(heard, at, length - at);
            // The canceller is told the played sound late or early, as after a hiccup of Windows.
            float[] told = [.. played];
            int skip = what switch { "sound skips 10 ms" => 480, "sound skips 30 ms back" => -1440, "new call (all starts anew)" => 700, _ => 0 };
            for (int i = at; skip != 0 && i < length; i++) told[i] = played[Math.Clamp(i + skip, 0, length - 1)];
            var mine = new float[length];
            for (int i = 18 * s; i < length; i++) mine[i] = me[(i - 18 * s) % me.Length] * .7f;
            var mic = new float[length];
            for (int i = 0; i < length; i++) mic[i] = heard[i] + mine[i] + (float)(random.NextDouble() - .5) * .002f;
            float[] raw = [.. mic];
            var canceller = new EchoCanceller();
            for (int i = 0; i + 480 <= length; i += 480)
            {
                canceller.Process(mic.AsSpan(i, 480), told.AsSpan(i, 480));
                if (show && skip != 0 && i >= at - 4800 && i < at + s && (i - at) % 2400 == 0) Log.Write($"    {(i - at) / 48} ms: {canceller.State}");
            }
            double Less(double a, double b) { double x = 1e-9, y = 1e-9; for (int i = (int)(a * s); i < (int)(b * s); i++) { x += raw[i] * (double)raw[i]; y += mic[i] * (double)mic[i]; } return 10 * Math.Log10(x / y); }
            double from = what == "first time ever" ? 0 : at / (double)s, xy = 0, xx = 0, yy = 0;
            for (int i = (int)(18.2 * s); i < 23.5 * s; i++) { double x = mine[i - 480], y = mic[i]; xy += x * y; xx += x * x; yy += y * y; }
            Log.Write($"{what,-28} echo less by {string.Join(" ", new[] { 0, .1, .2, .4, .7, 1, 2, 4 }.Zip([.1, .2, .4, .7, 1, 2, 4, 5.8], (a, b) => $"{Less(from + a, from + b),3:F0}"))} dB (0-.1 .1-.2 .2-.4 .4-.7 .7-1 1-2 2-4 4-6 s) | with me: fits {xy / Math.Sqrt(xx * yy):F2}, {10 * Math.Log10(yy / xx):+0.0;-0.0} dB");
        }
        return 0;
    }

    /// <summary>Plays a clip on one device, quietly; run as a program of its own, since our own sound is not listened to.</summary>
    public static int Play(string device, string clip)
    {
        using var all = new NAudio.CoreAudioApi.MMDeviceEnumerator();
        var to = all.EnumerateAudioEndPoints(NAudio.CoreAudioApi.DataFlow.Render, NAudio.CoreAudioApi.DeviceState.Active).First(d => d.FriendlyName.Contains(device));
        float[] x = NotesTest.Read(clip);
        float p = x.Max(Math.Abs);
        var sound = new NAudio.Wave.BufferedWaveProvider(NAudio.Wave.WaveFormat.CreateIeeeFloatWaveFormat(AudioFormat.SampleRate, 2)) { BufferLength = x.Length * 8 + 8, ReadFully = false };
        sound.AddSamples([.. x.SelectMany(v => { byte[] b = BitConverter.GetBytes(v * .6f / p); return b.Concat(b); })], 0, x.Length * 8);
        using var o = new NAudio.Wave.WasapiOut(to, NAudio.CoreAudioApi.AudioClientShareMode.Shared, true, 50);
        o.Init(sound);
        o.Play();
        while (o.PlaybackState == NAudio.Wave.PlaybackState.Playing) Thread.Sleep(50);
        return 0;
    }

    /// <summary>A real microphone and real speakers. The clip must be played by a program of its own meanwhile. Compares in memory how much of it is in the mic before and after.</summary>
    public static int Live(string mic, int seconds)
    {
        using var all = new NAudio.CoreAudioApi.MMDeviceEnumerator();
        var from = all.EnumerateAudioEndPoints(NAudio.CoreAudioApi.DataFlow.Capture, NAudio.CoreAudioApi.DeviceState.Active).First(d => d.FriendlyName.Contains(mic));
        using var speakers = new Speakers();
        speakers.Set(true);
        if (Speakers.Sound is not { } sound) return 1;
        using var room = new NAudio.CoreAudioApi.WasapiCapture(from, true, 20) { WaveFormat = NAudio.Wave.WaveFormat.CreateIeeeFloatWaveFormat(AudioFormat.SampleRate, 1) };
        var reader = new PlayedSound.Reader(sound);
        var echo = new EchoCanceller();
        List<float> raw = [], clean = [], far = [];
        var frame = new float[AudioFormat.FrameSamples];
        var played = new float[AudioFormat.FrameSamples];
        int filled = 0;
        room.DataAvailable += (_, e) =>
        {
            for (int i = 0; i + 4 <= e.BytesRecorded; i += 4)
            {
                frame[filled++] = BitConverter.ToSingle(e.Buffer, i);
                if (filled < frame.Length) continue;
                filled = 0;
                raw.AddRange(frame);
                reader.Read(played, Speakers.Now);
                far.AddRange(played);
                echo.Process(frame, played);
                clean.AddRange(frame);
            }
        };
        room.StartRecording();
        Thread.Sleep(seconds * 1000);
        room.StopRecording();
        Thread.Sleep(200);
        static float[] Down(List<float> x) => [.. Enumerable.Range(0, x.Count / 6).Select(i => (x[i * 6] + x[i * 6 + 1] + x[i * 6 + 2] + x[i * 6 + 3] + x[i * 6 + 4] + x[i * 6 + 5]) / 6)];
        foreach (int second in new[] { 0, 3 })
        {
            int at = second * AudioFormat.SampleRate;
            var (a, late) = LeakTest.Match(Down(far[at..]), Down(raw[at..]));
            var (b, _) = LeakTest.Match(Down(far[at..]), Down(clean[at..]));
            // How loud the echo is: the part of the mic that follows the played sound, in short pieces.
            double Part(List<float> x) { float[] f = Down(far[at..]), y = Down(x[at..]); double sum = 0; int n = 0; int shift = late * 8; for (int i = 800; i + 1600 + shift < y.Length; i += 1600) { double xy = 0, xx = 1e-9; for (int k = 0; k < 1600; k++) { xy += f[i + k] * (double)y[i + k + shift]; xx += f[i + k] * (double)f[i + k]; } sum += xy * xy / xx / 1600; n++; } return 10 * Math.Log10(sum / n + 1e-12); }
            Log.Write($"   mic {10 * Math.Log10(raw[at..].Average(v => (double)v * v)):F0} dB, of it echo at least {Part(raw):F0} dB; after: mic {10 * Math.Log10(clean[at..].Average(v => (double)v * v)):F0} dB, echo {Part(clean):F0} dB");
            Log.Write($"from second {second}: the played sound is in the mic {a:F0} times over chance ({late} ms later), after cancelling {b:F0} times (under 6 = nothing left)");
        }
        Log.Write($"hears {echo.Echo:F2}");
        return 0;
    }

    /// <summary>The real way of the played sound through Windows, with a made-up room behind it: checks times and clocks, which made-up sound cannot.</summary>
    public static int Route(string device, int seconds)
    {
        using var speakers = new Speakers();
        speakers.Set(true);
        if (Speakers.Sound is not { } sound) { Log.Write("no sound from Windows"); return 1; }
        using var all = new NAudio.CoreAudioApi.MMDeviceEnumerator();
        var from = all.EnumerateAudioEndPoints(NAudio.CoreAudioApi.DataFlow.Render, NAudio.CoreAudioApi.DeviceState.Active).First(d => d.FriendlyName.Contains(device));
        // The loopback of that one device stands for the microphone: it comes with that device's own clock and pieces.
        using var room = new NAudio.Wave.WasapiLoopbackCapture(from);
        int channels = room.WaveFormat.Channels, rate = room.WaveFormat.SampleRate, filled = 0;
        var line = new Queue<float>(Enumerable.Repeat(0f, rate * 45 / 1000));
        var frame = new float[AudioFormat.FrameSamples];
        var played = new float[AudioFormat.FrameSamples];
        var reader = new PlayedSound.Reader(sound);
        var echo = new EchoCanceller();
        double before = 0, after = 0;
        int n = 0;
        List<float> raw = [], far = [];
        room.DataAvailable += (_, e) =>
        {
            for (int i = 0; i + channels * 4 <= e.BytesRecorded; i += channels * 4)
            {
                line.Enqueue(BitConverter.ToSingle(e.Buffer, i));
                frame[filled++] = line.Dequeue() * .5f;
                if (filled < frame.Length) continue;
                filled = 0;
                double x = frame.Sum(v => (double)v * v);
                reader.Read(played, Speakers.Now);
                raw.AddRange(frame); far.AddRange(played);
                echo.Process(frame, played);
                if (++n > 250) { before += x; after += frame.Sum(v => (double)v * v); }
            }
        };
        room.StartRecording();
        Thread.Sleep(seconds * 1000);
        room.StopRecording();
        // Where is each piece of the played sound in the microphone? The distance should not change.
        const int w = 12_000;
        var places = new List<string>();
        for (int at = 48_000; at + w + 9600 < raw.Count; at += 24_000)
        {
            double best = 0; int where = 0;
            double xx = 0; for (int i = 0; i < w; i += 3) xx += far[at + i] * (double)far[at + i];
            if (xx < 1e-3) { places.Add("-"); continue; }
            for (int lag = -2400; lag < 9600; lag += 1)
            {
                double xy = 0, yy = 0;
                for (int i = 0; i < w; i += 7) { xy += far[at + i] * (double)raw[at + i + lag]; yy += raw[at + i + lag] * (double)raw[at + i + lag]; }
                double fit = xy / Math.Sqrt(yy * xx * 3 / 7 + 1e-12);
                if (fit > best) (best, where) = (fit, lag);
            }
            places.Add($"{where}({best:F2})");
        }
        Log.Write($"gaps {sound.Gaps}, new starts {sound.Jumps}, not there yet {sound.Empty} of {n}");
        Log.Write("distance in samples (fit): " + string.Join(" ", places));
        Log.Write($"{device} ({rate} Hz): echo less by {10 * Math.Log10(before / (after + 1e-12)):F0} dB in {n / 100.0:F0} s, hears {echo.Echo:F2}");
        return 0;
    }

    private static float[] Convolve(float[] x, float[] h, float gain)
    {
        int n = 1; while (n < x.Length + h.Length) n *= 2;
        float[] a = new float[n], b = new float[n], c = new float[n], d = new float[n];
        x.CopyTo(a, 0); h.CopyTo(c, 0);
        Fft.Run(a, b, false); Fft.Run(c, d, false);
        for (int i = 0; i < n; i++) (a[i], b[i]) = (a[i] * c[i] - b[i] * d[i], a[i] * d[i] + b[i] * c[i]);
        Fft.Run(a, b, true);
        return [.. a[..x.Length].Select(v => v * gain)];
    }
}
