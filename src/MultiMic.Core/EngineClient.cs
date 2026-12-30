using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace MultiMic.Core;

/// <summary>Keeps a connection to the engine and starts the engine whenever it is not running.</summary>
public sealed class EngineClient(string? settingsPath, bool startMuted) : IDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private NamedPipeClientStream? _pipe;
    private volatile bool _quitting;
    private bool _wasMuted = startMuted; // a restarted engine must never come back live when the user was muted
    private long _startedAt = -10_000;

    /// <summary>New state, or null when the engine is unreachable. Raised on a worker thread.</summary>
    public event Action<EngineState?>? StateChanged;

    /// <summary>While Windows is ending, a missing engine is not a crash and is not started again.</summary>
    public bool WindowsEnding { get => _windowsEnding; set => _windowsEnding = value; }
    private volatile bool _windowsEnding;

    /// <summary>Stops the engine and makes sure it is not started again.</summary>
    public async Task QuitAsync()
    {
        _quitting = true;
        await SendAsync(Command.Quit);
    }

    public void Start() => _ = Task.Run(RunAsync);

    public async Task SendAsync(string name, string? value = null)
    {
        try
        {
            if (_pipe is { IsConnected: true } pipe)
                await pipe.WriteAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new Command(name, value), Wire.Line) + "\n"));
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
    }

    private async Task RunAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                using var pipe = new NamedPipeClientStream(".", Wire.PipeName, PipeDirection.InOut,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.ConnectAsync(300, _stop.Token);
                _pipe = pipe;
                using var reader = new StreamReader(pipe, Encoding.UTF8);
                while (await reader.ReadLineAsync(_stop.Token) is { } line)
                    if (JsonSerializer.Deserialize<EngineState>(line, Wire.Line) is { } state)
                    {
                        _wasMuted = state.Muted;
                        StateChanged?.Invoke(state);
                    }
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) { return; }
            catch (Exception) { /* not running yet, or it went away */ }
            _pipe = null;
            if (_quitting || _stop.IsCancellationRequested) return;
            StateChanged?.Invoke(null);
            StartEngine();
        }
    }

    /// <summary>False for windows beside the tray icon, which alone looks after the engine.</summary>
    public bool MayStart { get; init; } = true;

    private void StartEngine()
    {
        if (!MayStart) { Thread.Sleep(300); return; }
        if (_windowsEnding || WindowsSession.Ending) { Thread.Sleep(200); return; }
        if (Environment.TickCount64 - _startedAt < 2000) return;
        _startedAt = Environment.TickCount64;
        try
        {
            var info = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "MultiMic.Engine.exe"))
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                ArgumentList = { "--service", "--tray", Environment.ProcessId.ToString() },
            };
            if (settingsPath is not null) { info.ArgumentList.Add("--settings"); info.ArgumentList.Add(settingsPath); }
            if (_wasMuted) info.ArgumentList.Add("--muted");
            Process.Start(SmallMemory.Use(info))?.Dispose();
        }
        catch (Exception) { /* shown as the error icon; tried again shortly */ }
    }

    public void Dispose() => _stop.Cancel();
}
