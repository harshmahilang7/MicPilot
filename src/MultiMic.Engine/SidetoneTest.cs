using System.Runtime.InteropServices;
using MultiMic.Core;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace MultiMic.Engine;

/// <summary>Lists outputs, then plays a very quiet hiss through <see cref="Sidetone"/> and finds it in what Windows plays.</summary>
public static class SidetoneTest
{
    public static int Run()
    {
        using var devices = new MMDeviceEnumerator();
        foreach (MMDevice d in devices.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active)) Log.Write($"{d.FriendlyName}: {(Sidetone.IsWorn(d) ? "headphones" : "speakers, never used")}");
        using MMDevice? phones = Sidetone.FindHeadphones(devices);
        if (phones is null) { Log.Write("No headphones"); return 1; }

        const int seconds = 4, total = seconds * AudioFormat.SampleRate;
        float[] sent = new float[total + 48000], heard = new float[total + 48000];
        int sentAt = 0, heardAt = 0;
        using var side = new Sidetone { Volume = 1, On = true };
        while (side.Device is null) Thread.Sleep(10);
        using var loop = new WasapiLoopbackCapture(phones) { WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(AudioFormat.SampleRate, 1) };
        long start = Environment.TickCount64;
        var clockStart = System.Diagnostics.Stopwatch.StartNew();
        loop.DataAvailable += (_, e) =>
        {
            var s = MemoryMarshal.Cast<byte, float>(e.Buffer.AsSpan(0, e.BytesRecorded));
            int at = (int)(clockStart.Elapsed.TotalSeconds * AudioFormat.SampleRate) - s.Length;
            if (heardAt == 0 || Math.Abs(at - heardAt) > 4800) heardAt = Math.Max(0, at);
            for (int i = 0; i < s.Length && heardAt < heard.Length; i++) heard[heardAt++] = s[i];
        };
        loop.StartRecording();
        var random = new Random(3);
        var frame = new float[AudioFormat.FrameSamples];
        using var clock = new AudioClock();
        while (sentAt < total)
        {
            clock.WaitNext();
            if (sentAt == 0) sentAt = (int)(clockStart.Elapsed.TotalSeconds * AudioFormat.SampleRate);
            for (int i = 0; i < frame.Length; i++) frame[i] = (float)(random.NextDouble() - 0.5) * 0.004f; // about -58 dB
            frame.CopyTo(sent, sentAt);
            sentAt += frame.Length;
            side.Push(frame);
        }
        loop.StopRecording();
        double best = 0; int lagBest = 0;
        for (int lag = 0; lag < 9600; lag++)
        {
            double xy = 0, xx = 1e-12, yy = 1e-12;
            for (int i = 48000; i < 144000; i += 3) { xy += sent[i] * heard[i + lag]; xx += sent[i] * sent[i]; yy += heard[i + lag] * heard[i + lag]; }
            double m = xy / Math.Sqrt(xx * yy);
            if (m > best) { best = m; lagBest = lag; }
        }
        Log.Write($"Heard in {phones.FriendlyName} after {lagBest / 48.0:F0} ms, match {best:P0}");
        return 0;
    }
}
