using System.IO.Pipes;
using System.Runtime.InteropServices;
using MultiMic.Core;
using MultiMic.Engine;

// Holds the "MultiMic" microphone that other apps have selected. It does nothing else, so that the
// microphone stays when the engine restarts, is updated or crashes: apps then hear a moment of
// silence instead of losing their microphone and silently moving to another one.
// From the engine: 1 and a frame, or 2 to end. To the engine: bit 0 plugged in, bit 1 in use.
using var single = new Mutex(true, @"Local\MultiMic.Mic", out bool first);
if (!first) return;

const int WaitForEngineSeconds = 60;
using var link = new VirtualMicLink();
long heardAt = Environment.TickCount64;
bool quit = false;

new Thread(() =>
{
    // Silence while there is no engine; the stream itself must never stop.
    using var clock = new AudioClock();
    var silence = new float[AudioFormat.FrameSamples];
    while (!Volatile.Read(ref quit))
    {
        clock.WaitNext();
        if (Environment.TickCount64 - Volatile.Read(ref heardAt) > 60) link.Push(silence);
    }
}) { IsBackground = true, Name = "Silence" }.Start();

_ = Task.Delay(8000).ContinueWith(_ => WindowsSession.GiveBackMemory()); // what starting needed

while (!quit)
{
    using var pipe = new NamedPipeServerStream(MicHost.PipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, 65536, 4096);
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(WaitForEngineSeconds));
    try { await pipe.WaitForConnectionAsync(timeout.Token); }
    catch (OperationCanceledException) { break; } // the engine is gone for good

    try
    {
        var kind = new byte[1];
        var frame = new float[AudioFormat.FrameSamples];
        int count = 0;
        byte told = 255;
        while (!quit)
        {
            await pipe.ReadExactlyAsync(kind);
            if (kind[0] == MicHost.End) { quit = true; break; }
            byte[] bytes = new byte[frame.Length * sizeof(float)];
            await pipe.ReadExactlyAsync(bytes);
            MemoryMarshal.Cast<byte, float>(bytes).CopyTo(frame);
            Volatile.Write(ref heardAt, Environment.TickCount64);
            link.Push(frame);
            byte status = (byte)((link.Connected ? 1 : 0) | (link.Streaming ? 2 : 0));
            if (status == told && count++ % 5 != 0) continue;
            told = status;
            await pipe.WriteAsync(new[] { status });
        }
    }
    catch (Exception ex) when (ex is IOException or EndOfStreamException or ObjectDisposedException) { }
}
Volatile.Write(ref quit, true);
