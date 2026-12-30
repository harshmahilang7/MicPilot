using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using MultiMic.Core;

namespace MultiMic.Engine;

/// <summary>Sends the voice to the process that holds the virtual mic, and starts that process when it is missing.</summary>
public sealed class MicHostClient : IDisposable
{
    private static readonly string[] Files = ["MultiMic.Mic.exe", "MultiMic.Mic.dll", "MultiMic.Mic.runtimeconfig.json", "MultiMic.Mic.deps.json", "MultiMic.Core.dll"];

    private readonly BlockingCollection<float[]> _toSend = new(20);
    private readonly CancellationTokenSource _stop = new();
    private readonly Thread _thread;
    private volatile byte _status;
    private volatile bool _keep;
    private long _startedAt = -10_000;

    public MicHostClient()
    {
        _thread = new Thread(Work) { IsBackground = true, Name = "Virtual mic", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    public bool Connected => (_status & 1) != 0;
    public bool Streaming => (_status & 2) != 0;

    /// <summary>Set before disposing when a new engine follows, so that apps keep their microphone.</summary>
    public bool KeepMic { set => _keep = value; }

    public void Push(ReadOnlySpan<float> frame) => _toSend.TryAdd(frame.ToArray()); // behind: drop, never delay

    private void Work()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                using var pipe = new NamedPipeClientStream(".", MicHost.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                try { pipe.Connect(200); }
                catch (TimeoutException) { StartHost(); continue; }
                Log.Write("Virtual mic process connected");
                while (_toSend.TryTake(out _)) { }
                _ = ReadStatusAsync(pipe);
                Send(pipe);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException or UnauthorizedAccessException)
            {
                Log.Write($"Virtual mic process: {ex.Message}");
            }
            _status = 0;
            _stop.Token.WaitHandle.WaitOne(100);
        }
    }

    private void Send(NamedPipeClientStream pipe)
    {
        var message = new byte[1 + AudioFormat.FrameSamples * sizeof(float)];
        message[0] = MicHost.Frame;
        try
        {
            foreach (float[] frame in _toSend.GetConsumingEnumerable(_stop.Token))
            {
                MemoryMarshal.AsBytes(frame.AsSpan()).CopyTo(message.AsSpan(1));
                pipe.Write(message);
            }
        }
        catch (OperationCanceledException)
        {
            if (!_keep) { pipe.WriteByte(MicHost.End); pipe.Flush(); }
        }
    }

    private async Task ReadStatusAsync(NamedPipeClientStream pipe)
    {
        var one = new byte[1];
        try { while (await pipe.ReadAsync(one) == 1) _status = one[0]; }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
        _status = 0;
    }

    /// <summary>Runs from a copy, so that the program's own files can be replaced while it goes on.</summary>
    private void StartHost()
    {
        if (Environment.TickCount64 - _startedAt < 3000) return;
        _startedAt = Environment.TickCount64;
        string all = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MultiMic", "mic");
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (string f in Files) hash.AppendData(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, f)));
        string folder = Path.Combine(all, Convert.ToHexString(hash.GetHashAndReset())[..12]);
        if (!File.Exists(Path.Combine(folder, "complete")))
        {
            if (Directory.Exists(all)) foreach (string old in Directory.GetDirectories(all)) try { Directory.Delete(old, true); } catch (Exception) { /* still in use */ }
            Directory.CreateDirectory(folder);
            foreach (string f in Files) File.Copy(Path.Combine(AppContext.BaseDirectory, f), Path.Combine(folder, f), true);
            File.WriteAllText(Path.Combine(folder, "complete"), "");
        }
        Process.Start(new ProcessStartInfo(Path.Combine(folder, Files[0])) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = folder })?.Dispose();
    }

    public void Dispose()
    {
        _stop.Cancel();
        _thread.Join(2000);
    }
}
