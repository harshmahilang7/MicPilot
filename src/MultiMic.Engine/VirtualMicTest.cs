using System.Diagnostics;
using System.Runtime.InteropServices;
using MultiMic.Core;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace MultiMic.Engine;

/// <summary>Sends a test tone into the virtual mic, records it back like a chat app would, and measures it.</summary>
public static class VirtualMicTest
{
    private const double Hz = 1000, Amplitude = 0.25;

    /// <param name="raw">Record without the voice processing that Windows adds for normal apps.</param>
    public static int Run(int seconds, bool raw)
    {
        if (!VirtualMicLink.DriverInstalled) { Log.Write("Driver not installed"); return 1; }
        using var link = new VirtualMicLink();
        bool stop = false, tone = false;
        long toneAt = 0;
        var audio = new Thread(() =>
        {
            using var clock = new AudioClock();
            var frame = new float[AudioFormat.FrameSamples];
            long n = 0;
            while (!Volatile.Read(ref stop))
            {
                clock.WaitNext();
                if (Volatile.Read(ref tone))
                {
                    if (n == 0) Volatile.Write(ref toneAt, Stopwatch.GetTimestamp());
                    for (int i = 0; i < frame.Length; i++) frame[i] = (float)(Amplitude * Math.Sin(2 * Math.PI * Hz * n++ / AudioFormat.SampleRate));
                }
                link.Push(frame);
            }
        }) { Priority = ThreadPriority.Highest };
        audio.Start();
        try
        {
            using var devices = new MMDeviceEnumerator();
            MMDevice? mic = null;
            var wait = Stopwatch.StartNew();
            while (mic is null && wait.Elapsed.TotalSeconds < 20)
            {
                Thread.Sleep(250);
                mic = devices.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active).FirstOrDefault(d => d.FriendlyName.Contains("MultiMic"));
            }
            if (mic is null) { Log.Write("Windows did not show the microphone"); return 1; }
            Log.Write($"Windows shows \"{mic.FriendlyName}\", {mic.AudioClient.MixFormat}, after {wait.Elapsed.TotalSeconds:F1} s");

            AudioEndpointVolume level = mic.AudioEndpointVolume;
            Log.Write($"Windows level {level.MasterVolumeLevelScalar:P0} = {level.MasterVolumeLevel:F1} dB (range {level.VolumeRange.MinDecibels:F1} to {level.VolumeRange.MaxDecibels:F1}), hardware support {level.HardwareSupport}");

            var got = new List<float>();
            long heardAt = 0;
            using var capture = new WasapiCapture(mic, true, 20) { WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(AudioFormat.SampleRate, 1) };
            if (raw)
            {
                RawCapture.TryEnable(capture);
            }
            capture.DataAvailable += (_, e) =>
            {
                foreach (float s in MemoryMarshal.Cast<byte, float>(e.Buffer.AsSpan(0, e.BytesRecorded)))
                {
                    if (heardAt == 0 && Math.Abs(s) > 0.05) heardAt = Stopwatch.GetTimestamp();
                    if (heardAt != 0) got.Add(s);
                }
            };
            capture.StartRecording();
            Thread.Sleep(1500);
            Log.Write($"Streaming: {link.Streaming}");
            Volatile.Write(ref tone, true);
            using var me = Process.GetCurrentProcess();
            TimeSpan cpu = me.TotalProcessorTime;
            Thread.Sleep(seconds * 1000);
            me.Refresh();
            double load = (me.TotalProcessorTime - cpu).TotalMilliseconds / (seconds * 10.0);
            capture.StopRecording();
            Thread.Sleep(300);
            Report(got, seconds, heardAt == 0 ? double.NaN : Stopwatch.GetElapsedTime(toneAt, heardAt).TotalMilliseconds, load, link.DroppedSamples);
            return got.Count > 0 ? 0 : 1;
        }
        finally { Volatile.Write(ref stop, true); audio.Join(); }
    }

    /// <summary>Opens and closes the virtual mic over and over, as chat apps do. Survives it being unplugged.</summary>
    public static int OpenClose(int seconds, int holdMs)
    {
        using var devices = new MMDeviceEnumerator();
        var clock = Stopwatch.StartNew();
        int opened = 0, failed = 0, silent = 0;
        while (clock.Elapsed.TotalSeconds < seconds)
        {
            try
            {
                using MMDevice? mic = devices.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active).FirstOrDefault(d => d.FriendlyName.Contains("MultiMic"));
                if (mic is null) { Thread.Sleep(50); continue; }
                using var capture = new WasapiCapture(mic, true, 20);
                int bytes = 0;
                capture.DataAvailable += (_, e) => bytes += e.BytesRecorded;
                capture.StartRecording();
                Thread.Sleep(holdMs);
                opened++;
                if (bytes == 0) silent++;
            }
            catch (Exception) { failed++; Thread.Sleep(50); }
        }
        Log.Write($"opened {opened}, no data {silent}, failed {failed}");
        return 0;
    }

    /// <summary>
    /// With the app running and one mic forced, records that mic and the virtual mic together and
    /// finds how much later the sound arrives. Audio stays in memory only.
    /// </summary>
    public static int MeasureDelay(string realMic, int seconds)
    {
        using var devices = new MMDeviceEnumerator();
        MMDevice[] all = [.. devices.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active)];
        MMDevice? real = all.FirstOrDefault(d => d.FriendlyName.Contains(realMic)), virt = all.FirstOrDefault(d => d.FriendlyName.Contains("MultiMic"));
        if (real is null || virt is null) { Log.Write("Microphone not found"); return 1; }

        long start = Stopwatch.GetTimestamp();
        int total = seconds * AudioFormat.SampleRate;
        float[] a = new float[total], b = new float[total];
        WasapiCapture Record(MMDevice d, float[] into)
        {
            var c = new WasapiCapture(d, true, 20) { WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(AudioFormat.SampleRate, 1) };
            RawCapture.TryEnable(c);
            int at = -1;
            c.DataAvailable += (_, e) =>
            {
                var s = MemoryMarshal.Cast<byte, float>(e.Buffer.AsSpan(0, e.BytesRecorded));
                // Placed by arrival time once, then by sample count.
                if (at < 0) at = Math.Max(0, (int)(Stopwatch.GetElapsedTime(start).TotalSeconds * AudioFormat.SampleRate) - s.Length);
                int n = Math.Min(s.Length, into.Length - at);
                if (n > 0) { s[..n].CopyTo(into.AsSpan(at)); at += n; }
            };
            c.StartRecording();
            return c;
        }
        using (Record(real, a)) using (Record(virt, b)) Thread.Sleep(seconds * 1000);

        // Best match between the two recordings, skipping the first second.
        int from = AudioFormat.SampleRate, length = total - from - AudioFormat.SampleRate / 2;
        double best = 0, energyA = 0;
        int bestLag = 0;
        for (int i = 0; i < length; i++) energyA += a[from + i] * (double)a[from + i];
        for (int lag = -2400; lag <= 9600; lag += 4)
        {
            double sum = 0, energyB = 0;
            for (int i = 0; i < length; i += 3) { sum += a[from + i] * (double)b[from + i + lag]; energyB += b[from + i + lag] * (double)b[from + i + lag]; }
            double match = Math.Abs(sum) * 3 / Math.Sqrt(energyA * energyB * 3 + 1e-12);
            if (match > best) { best = match; bestLag = lag; }
        }
        Log.Write($"{real.FriendlyName} -> {virt.FriendlyName}: {bestLag / 48.0:F0} ms later, match {best:P0}, level {10 * Math.Log10(energyA / length + 1e-12):F0} dB, quietest moments {Quiet(a, from, length):F0} -> {Quiet(b, from, length):F0} dB");
        return 0;
    }

    private static void Report(List<float> s, int seconds, double delayMs, double cpu, long dropped)
    {
        // A pure tone obeys x[n] = 2cos(w)x[n-1] - x[n-2]. Lost, repeated or late samples break that.
        double k = 2 * Math.Cos(2 * Math.PI * Hz / AudioFormat.SampleRate);
        int breaks = 0, lastBreak = -1000;
        for (int i = 2; i < s.Count; i++)
            if (Math.Abs(s[i] - (k * s[i - 1] - s[i - 2])) > 0.004 && i - lastBreak > 48) { breaks++; lastBreak = i; }
        Log.Write($"Recorded {s.Count / (double)AudioFormat.SampleRate:F2} s of {seconds} s, delay {delayMs:F0} ms, peak {(s.Count > 0 ? s.Max() : 0):F3} (sent {Amplitude})");
        Log.Write("Level per half second: " + string.Join(" ", s.Chunk(AudioFormat.SampleRate / 2).Select(c => $"{Math.Sqrt(c.Average(x => (double)x * x)) * Math.Sqrt(2):F3}")));
        Log.Write($"Glitches: {breaks}, samples dropped before Windows: {dropped}, CPU {cpu:F2}% of one core");
    }

    // Level of the quietest tenth of the recording: the background noise.
    private static double Quiet(float[] s, int from, int length) => s.AsSpan(from, length).ToArray().Chunk(AudioFormat.FrameSamples)
        .Select(c => 10 * Math.Log10(c.Average(x => (double)x * x) + 1e-12)).Order().ElementAt(length / AudioFormat.FrameSamples / 10);
}
