using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using MultiMic.Core;

namespace MultiMic.Engine;

/// <summary>
/// Runs voice isolation in its own process. All its memory goes back to Windows when it is turned
/// off, and a crash there cannot stop the microphone.
/// </summary>
public sealed class VoiceProcess : IVoiceFilter
{
    private static readonly string Tool = Path.Combine(AppContext.BaseDirectory, "MultiMic.Voice.exe");
    private readonly BlockingCollection<float[]> _toSend = new(20);
    private readonly MicBuffer _received = new();
    private readonly float[] _voice;
    private volatile bool _stopping, _ready, _failed;
    private Process? _process;

    /// <summary>What each voice is like, for telling people apart; null when a recording is too short.</summary>
    public static float[]?[] Describe(IEnumerable<float[]?> recordings)
    {
        using var p = System.Diagnostics.Process.Start(new ProcessStartInfo(Tool, ["--who"]) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true })!;
        try
        {
            Stream to = p.StandardInput.BaseStream, from = p.StandardOutput.BaseStream;
            var result = new List<float[]?>();
            var count = new int[1];
            foreach (float[]? sound in recordings)
            {
                if (sound is not { Length: > 0 }) { result.Add(null); continue; }
                count[0] = sound.Length;
                to.Write(MemoryMarshal.AsBytes(count.AsSpan()));
                to.Write(MemoryMarshal.AsBytes(sound.AsSpan()));
                to.Flush();
                from.ReadExactly(MemoryMarshal.AsBytes(count.AsSpan()));
                var like = new float[count[0]];
                from.ReadExactly(MemoryMarshal.AsBytes(like.AsSpan()));
                result.Add(like.Length > 0 ? like : null);
            }
            return [.. result];
        }
        finally { try { p.Kill(); } catch (InvalidOperationException) { } } // done, its memory is free at once
    }

    public VoiceProcess(float[] voice)
    {
        _voice = voice;
        new Thread(Supervise) { IsBackground = true, Name = "Voice isolation" }.Start();
    }

    public bool Failed => _failed;

    public void Process(Span<float> frame)
    {
        if (_ready) _toSend.TryAdd(frame.ToArray()); // when it falls behind, sound is dropped, never delayed
        _received.Read(frame);
    }

    private void Supervise()
    {
        int failures = 0;
        while (!_stopping)
        {
            long started = Environment.TickCount64;
            try { RunOnce(); }
            catch (Exception ex) { Log.Write($"Voice isolation: {ex.Message}"); }
            _ready = false;
            if (_stopping || WindowsSession.Ending) break;
            failures = Environment.TickCount64 - started > 60_000 ? 1 : failures + 1;
            _failed = failures >= 3;
            Log.Write($"Voice isolation stopped by itself ({failures})");
            Thread.Sleep(_failed ? 10_000 : 100);
        }
    }

    private void RunOnce()
    {
        using Process p = System.Diagnostics.Process.Start(new ProcessStartInfo(Tool, "--run")
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, CreateNoWindow = true, UseShellExecute = false,
        })!;
        _process = p;
        try
        {
            if (_stopping) return;
            p.PriorityClass = ProcessPriorityClass.High; // late sound is lost sound
            Stream input = p.StandardInput.BaseStream, output = p.StandardOutput.BaseStream;
            input.Write(BitConverter.GetBytes(_voice.Length));
            input.Write(MemoryMarshal.AsBytes(_voice.AsSpan()));
            input.Flush();

            var count = new byte[4];
            output.ReadExactly(count); // ready
            while (_toSend.TryTake(out _)) { }
            _ready = true;
            _failed = false;
            Log.Write("Voice isolation ready");
            using var ended = new CancellationTokenSource();
            var writer = new Thread(() =>
            {
                try
                {
                    foreach (float[] frame in _toSend.GetConsumingEnumerable(ended.Token))
                    {
                        input.Write(MemoryMarshal.AsBytes(frame.AsSpan()));
                        input.Flush();
                    }
                }
                catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException) { }
            }) { IsBackground = true, Name = "Voice isolation input", Priority = ThreadPriority.AboveNormal };
            writer.Start();
            try
            {
                while (true)
                {
                    output.ReadExactly(count);
                    var samples = new float[BitConverter.ToInt32(count)];
                    output.ReadExactly(MemoryMarshal.AsBytes(samples.AsSpan()));
                    _received.Write(samples);
                }
            }
            catch (EndOfStreamException) { }
            finally { ended.Cancel(); writer.Join(1000); }
        }
        finally
        {
            _process = null;
            try { p.Kill(); } catch (Exception) { /* already gone */ }
        }
    }

    public void Dispose()
    {
        Log.Write($"Voice isolation: sound ran out {_received.Starved} times, jumped {_received.Skipped} times");
        _stopping = true;
        try { _process?.Kill(); } catch (Exception) { /* already gone */ }
    }
}
