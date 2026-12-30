using System.Runtime.InteropServices;
using MultiMic.Core;

namespace MultiMic.Engine;

/// <summary>
/// Everything the PC plays on any device, except what this program plays itself ("Hear my voice").
/// Windows 10 2004 and later. Headphones can be changed meanwhile.
/// </summary>
public sealed unsafe class OthersCapture : IDisposable
{
    private readonly IAudioClient _client;
    private readonly IAudioCaptureClient _capture;
    private readonly AutoResetEvent _data = new(false);
    private readonly Thread _thread;
    private volatile bool _stop;

    /// <param name="heard">Gets 48 kHz mono.</param>
    public OthersCapture(Action<float[]> heard)
    {
        var parameters = new Parameters { Type = 1, Process = (uint)Environment.ProcessId, Mode = 1 }; // process loopback, all but this one
        var variant = new BlobVariant { Kind = 65, Size = (uint)sizeof(Parameters), Data = (nint)(&parameters) };
        var done = new Completed();
        ActivateAudioInterfaceAsync("VAD\\Process_Loopback", typeof(IAudioClient).GUID, (nint)(&variant), done, out IAsyncOperation operation);
        if (!done.Event.WaitOne(5000)) throw new TimeoutException("Windows does not answer");
        operation.GetActivateResult(out int result, out object unknown);
        Marshal.ThrowExceptionForHR(result);
        _client = (IAudioClient)unknown;

        var format = new Format { Tag = 3, Channels = 2, Rate = AudioFormat.SampleRate, BytesPerSecond = AudioFormat.SampleRate * 8, Align = 8, Bits = 32 };
        const uint loopback = 0x20000, events = 0x40000, convert = 0x80000000;
        Guid none = Guid.Empty, wanted = typeof(IAudioCaptureClient).GUID;
        _client.Initialize(0, loopback | events | convert, 2_000_000, 0, (nint)(&format), ref none);
        _client.SetEventHandle(_data.SafeWaitHandle.DangerousGetHandle());
        _client.GetService(ref wanted, out object service);
        _capture = (IAudioCaptureClient)service;
        _client.Start();
        _thread = new Thread(() => Read(heard)) { IsBackground = true, Name = "Others" };
        _thread.Start();
    }

    private void Read(Action<float[]> heard)
    {
        long last = Environment.TickCount64;
        while (!_stop)
        {
            if (!_data.WaitOne(200))
            {
                // Nothing plays: that is silence, which ends a sentence.
                long now = Environment.TickCount64;
                heard(new float[(now - last) * AudioFormat.SampleRate / 1000]);
                last = now;
                continue;
            }
            try
            {
                while (_capture.GetNextPacketSize(out uint waiting) == 0 && waiting > 0)
                {
                    if (_capture.GetBuffer(out nint data, out uint frames, out uint flags, out _, out _) != 0) break;
                    var mono = new float[frames];
                    if ((flags & 2) == 0) for (int i = 0; i < mono.Length; i++) mono[i] = (((float*)data)[i * 2] + ((float*)data)[i * 2 + 1]) / 2;
                    _capture.ReleaseBuffer(frames);
                    heard(mono);
                    last = Environment.TickCount64;
                }
            }
            catch (COMException ex) { Log.Write($"Notes: {ex.Message}"); return; }
        }
    }

    public void Dispose()
    {
        _stop = true;
        _data.Set();
        _thread.Join(2000);
        try { _client.Stop(); } catch (COMException) { /* the audio service is gone */ }
        Marshal.ReleaseComObject(_capture);
        Marshal.ReleaseComObject(_client);
    }

    [StructLayout(LayoutKind.Sequential)] private struct Parameters { public int Type; public uint Process; public int Mode; }
    [StructLayout(LayoutKind.Explicit, Size = 24)] private struct BlobVariant { [FieldOffset(0)] public ushort Kind; [FieldOffset(8)] public uint Size; [FieldOffset(16)] public nint Data; }
    [StructLayout(LayoutKind.Sequential, Pack = 2)] private struct Format { public ushort Tag, Channels; public int Rate, BytesPerSecond; public ushort Align, Bits, Extra; }

    [DllImport("mmdevapi", ExactSpelling = true, PreserveSig = false)]
    private static extern void ActivateAudioInterfaceAsync([MarshalAs(UnmanagedType.LPWStr)] string path, [MarshalAs(UnmanagedType.LPStruct)] Guid wanted, nint parameters, ICompletion done, out IAsyncOperation operation);

    [ComImport, Guid("94ea2b94-e9cc-49e0-c0ff-ee64ca8f5b90"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)] private interface IAgile { }
    [ComImport, Guid("41D949AB-9862-444A-80F6-C261334DA5EB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)] private interface ICompletion { void ActivateCompleted(IAsyncOperation operation); }
    [ComImport, Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAsyncOperation { void GetActivateResult(out int result, [MarshalAs(UnmanagedType.IUnknown)] out object activated); }

    private sealed class Completed : ICompletion, IAgile
    {
        public ManualResetEvent Event { get; } = new(false);
        public void ActivateCompleted(IAsyncOperation operation) => Event.Set();
    }

    [ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioClient
    {
        void Initialize(int share, uint flags, long buffer, long period, nint format, ref Guid session);
        void GetBufferSize(out uint frames);
        void GetStreamLatency(out long latency);
        void GetCurrentPadding(out uint frames);
        void IsFormatSupported(int share, nint format, out nint closest);
        void GetMixFormat(out nint format);
        void GetDevicePeriod(out long usual, out long least);
        void Start();
        void Stop();
        void Reset();
        void SetEventHandle(nint handle);
        void GetService(ref Guid wanted, [MarshalAs(UnmanagedType.IUnknown)] out object service);
    }

    [ComImport, Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioCaptureClient
    {
        [PreserveSig] int GetBuffer(out nint data, out uint frames, out uint flags, out ulong position, out ulong time);
        [PreserveSig] int ReleaseBuffer(uint frames);
        [PreserveSig] int GetNextPacketSize(out uint frames);
    }

#if TOOLS
    /// <summary>Test: a very soft tone from another program must be heard, one from this program must not.</summary>
    public static int Test(string otherWav)
    {
        var got = new List<float>();
        using (var others = new OthersCapture(s => { lock (got) got.AddRange(s); }))
        {
            using var other = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ffplay", ["-nodisp", "-autoexit", "-loglevel", "quiet", otherWav]) { UseShellExecute = false, CreateNoWindow = true })!;
            using var own = new NAudio.Wave.WasapiOut(NAudio.CoreAudioApi.AudioClientShareMode.Shared, 50);
            own.Init(new NAudio.Wave.SampleProviders.SampleToWaveProvider(new NAudio.Wave.SampleProviders.SignalGenerator(48000, 2) { Frequency = 1870, Gain = 0.003 }));
            own.Play();
            Thread.Sleep(4000);
            own.Stop();
            if (!other.HasExited) other.Kill();
        }
        float[] x = [.. got];
        double Level(double hz)
        {
            double re = 0, im = 0;
            for (int i = 0; i < x.Length; i++) { double a = 2 * Math.PI * hz * i / 48000; re += x[i] * Math.Cos(a); im += x[i] * Math.Sin(a); }
            return 20 * Math.Log10(2 * Math.Sqrt(re * re + im * im) / Math.Max(1, x.Length) + 1e-9);
        }
        Log.Write($"{x.Length / 48000.0:F1} s heard; other program {Level(1330):F0} dB, this program {Level(1870):F0} dB, nearby {Level(1600):F0} dB");
        return 0;
    }
#endif
}
