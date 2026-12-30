using System.Runtime.InteropServices;
using MultiMic.Core;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace MultiMic.Engine;

/// <summary>Prints the level of every mic and of the headphones side by side, ten times a second. Keeps no sound.</summary>
public static class LevelWatch
{
    public static int Run(int seconds)
    {
        using var devices = new MMDeviceEnumerator();
        var sources = devices.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active).ToList();
        if (Sidetone.FindHeadphones(devices) is { } phones) sources.Add(phones);
        int slots = seconds * 10;
        var power = sources.Select(_ => new double[slots + 20]).ToArray();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var open = new List<WasapiCapture>();
        for (int k = 0; k < sources.Count; k++)
        {
            double[] mine = power[k];
            MMDevice d = sources[k];
            WasapiCapture c = d.DataFlow == DataFlow.Render ? new WasapiLoopbackCapture(d) : new WasapiCapture(d, true, 20);
            c.WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(AudioFormat.SampleRate, 1);
            if (d.DataFlow == DataFlow.Capture) RawCapture.TryEnable(c);
            c.DataAvailable += (_, e) =>
            {
                int slot = Math.Min(slots + 19, (int)(clock.Elapsed.TotalSeconds * 10));
                foreach (float s in MemoryMarshal.Cast<byte, float>(e.Buffer.AsSpan(0, e.BytesRecorded))) mine[slot] += s * s;
            };
            c.StartRecording();
            open.Add(c);
        }
        Thread.Sleep(seconds * 1000 + 200);
        foreach (WasapiCapture c in open) c.Dispose();
        Console.WriteLine("t;" + string.Join(";", sources.Select(s => s.FriendlyName)));
        for (int i = 0; i < slots; i++) Console.WriteLine($"{i / 10.0:F1};" + string.Join(";", power.Select(p => $"{10 * Math.Log10(p[i] / 4800 + 1e-10):F0}")));
        return 0;
    }

    /// <summary>Plays a barely audible hiss through <see cref="Sidetone"/> and counts interruptions in what Windows plays.</summary>
    public static int Gaps(int seconds)
    {
        using var devices = new MMDeviceEnumerator();
        using MMDevice? phones = Sidetone.FindHeadphones(devices);
        if (phones is null) return 1;
        using var side = new Sidetone { Volume = 1, On = true };
        while (side.Device is null) Thread.Sleep(10);
        double sum = 0; int n = 0; var levels = new List<double>(); var packets = new List<long>();
        using var loop = new WasapiLoopbackCapture(phones) { WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(AudioFormat.SampleRate, 1) };
        loop.DataAvailable += (_, e) =>
        {
            foreach (float s in MemoryMarshal.Cast<byte, float>(e.Buffer.AsSpan(0, e.BytesRecorded))) { sum += s * s; if (++n == 240) { levels.Add(sum / n); sum = 0; n = 0; } }
        };
        var random = new Random(3);
        var frame = new float[AudioFormat.FrameSamples];
        using var clock = new AudioClock();
        loop.StartRecording();
        for (int i = 0; i < seconds * 100; i++)
        {
            clock.WaitNext();
            for (int k = 0; k < frame.Length; k++) frame[k] = (float)(random.NextDouble() - 0.5) * 0.004f;
            side.Push(frame);
            if (i % 500 == 499) Log.Write($"after {(i + 1) / 100} s: ran out {side.Breaks.Starved}, jumped {side.Breaks.Skipped}");
        }
        loop.StopRecording();
        double usual = levels.Order().ElementAt(levels.Count / 4);
        var bad = levels.Select((l, i) => (l, i)).Skip(100).Take(levels.Count - 120).Where(x => x.l < usual * 0.25).ToList();
        Log.Write($"{seconds} s: {bad.Count} pieces of 5 ms missing, at {string.Join(" ", bad.Take(40).Select(b => $"{b.i * 0.005:F2}"))}");
        return 0;
    }

    /// <summary>Listens to what Windows sends to the headphones and counts abrupt holes in it. Keeps no sound.</summary>
    public static int Holes(int seconds)
    {
        using var devices = new MMDeviceEnumerator();
        using MMDevice? phones = Sidetone.FindHeadphones(devices);
        if (phones is null) return 1;
        const int block = 48; // 1 ms
        var levels = new List<float>();
        double sum = 0; int n = 0;
        using var loop = new WasapiLoopbackCapture(phones) { WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(AudioFormat.SampleRate, 1) };
        loop.DataAvailable += (_, e) =>
        {
            foreach (float s in MemoryMarshal.Cast<byte, float>(e.Buffer.AsSpan(0, e.BytesRecorded))) { sum += s * s; if (++n == block) { levels.Add((float)(10 * Math.Log10(sum / n + 1e-12))); sum = 0; n = 0; } }
        };
        loop.StartRecording();
        Thread.Sleep(seconds * 1000);
        loop.StopRecording();
        int holes = 0, loud = 0; var sizes = new List<int>();
        for (int i = 5; i < levels.Count - 5; i++)
        {
            if (levels[i] > -45) loud++;
            if (levels[i] > -85 || levels[i - 1] < -45) continue; // falls from speech to nothing within 1 ms
            int end = i;
            while (end < levels.Count && levels[end] < -85) end++;
            if (end < levels.Count && end - i <= 200 && levels[Math.Min(end + 1, levels.Count - 1)] > -50) { holes++; sizes.Add(end - i); }
            i = end;
        }
        Log.Write($"{phones.FriendlyName}: {loud / 1000.0:F1} s of sound in {seconds} s, {holes} abrupt holes{(holes > 0 ? $" of {string.Join(", ", sizes.Take(20))} ms" : "")}");
        return 0;
    }
}
