using System.Numerics;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace MultiMic.Engine;

/// <summary>Finds out whether a microphone hears what this PC plays: records both in memory and compares. Keeps nothing.</summary>
public static class LeakTest
{
    private const int Rate = 8000, Size = 1 << 18;

    public static int Run(int seconds)
    {
        using var all = new MMDeviceEnumerator();
        var takes = new List<(string Name, IWaveIn In, List<float> Sound)>();
        void Take(string name, IWaveIn source)
        {
            var sound = new List<float>();
            WaveFormat f = source.WaveFormat;
            double at = 0;
            float held = 0; int n = 0;
            source.DataAvailable += (_, e) =>
            {
                lock (sound)
                    for (int i = 0; i + f.BlockAlign <= e.BytesRecorded; i += f.BlockAlign)
                    {
                        held += f.BitsPerSample == 32 ? BitConverter.ToSingle(e.Buffer, i) : BitConverter.ToInt16(e.Buffer, i) / 32768f; n++;
                        if ((at += Rate) >= f.SampleRate) { at -= f.SampleRate; sound.Add(held / n); held = 0; n = 0; }
                    }
            };
            takes.Add((name, source, sound));
        }
        foreach (MMDevice d in all.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active)) Take("OUT " + d.FriendlyName, new WasapiLoopbackCapture(d));
        // Loopback gives nothing while nothing plays; silence keeps it in step with the mics.
        var quiet = new List<WasapiOut>();
        foreach (MMDevice d in all.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active)) { var o = new WasapiOut(d, AudioClientShareMode.Shared, true, 100); o.Init(new SilenceProvider(d.AudioClient.MixFormat)); o.Play(); quiet.Add(o); }
        foreach (MMDevice d in all.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active)) if (!d.FriendlyName.Contains("MicPilot")) Take("MIC " + d.FriendlyName, new WasapiCapture(d, true, 50));
        Thread.Sleep(300);
        foreach (var t in takes) t.In.StartRecording();
        Thread.Sleep(seconds * 1000);
        foreach (var t in takes) t.In.StopRecording();
        Thread.Sleep(300);
        foreach (WasapiOut o in quiet) o.Dispose();
        static double Db(IEnumerable<float> x) => 10 * Math.Log10(x.Select(v => (double)v * v).DefaultIfEmpty(0).Average() + 1e-12);
        foreach (var o in takes.Where(t => t.Name.StartsWith("OUT")))
        {
            float[] played = [.. o.Sound];
            Log.Write($"{o.Name}: {Db(played):F0} dB, {played.Length / (double)Rate:F1} s");
            if (Db(played) < -75) continue;
            Complex[] a = White(played);
            foreach (var m in takes.Where(t => t.Name.StartsWith("MIC")))
            {
                Complex[] b = White([.. m.Sound]);
                for (int i = 0; i < Size; i++) b[i] *= Complex.Conjugate(a[i]);
                Fft(b, true);
                // The sound can only arrive after it was played, within half a second.
                double spread = Math.Sqrt(b.Sum(v => v.Real * v.Real) / Size), best = 0;
                int late = 0;
                for (int i = -Rate / 5; i < Rate / 2; i++) { double v = Math.Abs(b[(i + Size) % Size].Real); if (v > best) (best, late) = (v, i); }
                Log.Write($"   {m.Name}: {Db(m.Sound):F0} dB, hears it: {(best / spread > 9 ? "YES" : "no")} ({best / spread:F0} times chance, {late * 1000 / Rate} ms later)");
            }
        }
        return 0;
    }

    /// <summary>How surely the played sound is in the other, in times over chance, and how many ms later. 8000 Hz.</summary>
    public static (double Times, int Late) Match(float[] played, float[] heard)
    {
        Complex[] a = White(played), b = White(heard);
        for (int i = 0; i < Size; i++) b[i] *= Complex.Conjugate(a[i]);
        Fft(b, true);
        double spread = Math.Sqrt(b.Sum(v => v.Real * v.Real) / Size), best = 0;
        int late = 0;
        for (int i = -Rate / 10; i < Rate / 2; i++) { double v = Math.Abs(b[(i + Size) % Size].Real); if (v > best) (best, late) = (v, i); }
        return (best / spread, late * 1000 / Rate);
    }

    private static Complex[] White(float[] x)
    {
        var a = new Complex[Size];
        for (int i = 0; i < Math.Min(x.Length, Size / 2); i++) a[i] = x[i];
        Fft(a, false);
        double top = a.Max(v => v.Magnitude);
        for (int i = 0; i < Size; i++) { double f = Math.Min(i, Size - i) * (double)Rate / Size; a[i] = f is > 200 and < 3500 ? a[i] / (a[i].Magnitude + top * 1e-3 + 1e-12) : 0; }
        return a;
    }

    private static void Fft(Complex[] a, bool back)
    {
        for (int i = 1, j = 0; i < a.Length; i++) { int bit = a.Length >> 1; for (; (j & bit) != 0; bit >>= 1) j ^= bit; j ^= bit; if (i < j) (a[i], a[j]) = (a[j], a[i]); }
        for (int len = 2; len <= a.Length; len <<= 1)
        {
            Complex step = Complex.FromPolarCoordinates(1, (back ? 2 : -2) * Math.PI / len);
            for (int i = 0; i < a.Length; i += len) { Complex w = 1; for (int k = 0; k < len / 2; k++) { Complex u = a[i + k], v = a[i + k + len / 2] * w; a[i + k] = u + v; a[i + k + len / 2] = u - v; w *= step; } }
        }
    }
}
