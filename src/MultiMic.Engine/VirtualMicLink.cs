using System.Diagnostics;
using MultiMic.Core.VirtualMic;

namespace MultiMic.Engine;

/// <summary>Keeps the "MultiMic" microphone plugged in to Windows through the usbip-win2 driver.</summary>
public sealed class VirtualMicLink : IDisposable
{
    private static readonly string Tool = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "USBip", "usbip.exe");

    private readonly UsbMicServer _server = new();
    private readonly ManualResetEventSlim _stop = new();
    private readonly Thread _thread;
    private string? _hubPort;

    public VirtualMicLink()
    {
        _thread = new Thread(Supervise) { IsBackground = true, Name = "Virtual mic" };
        _thread.Start();
    }

    public static bool DriverInstalled => File.Exists(Tool);
    public bool Connected => _server.Connected;
    public bool Streaming => _server.Streaming;
    public long DroppedSamples => _server.DroppedSamples;
    public void Push(ReadOnlySpan<float> frame) => _server.Push(frame);

    private void Supervise()
    {
        int waitMs = 0;
        while (!_stop.Wait(waitMs))
        {
            waitMs = 1000;
            if (_server.Connected || !DriverInstalled) continue;
            try
            {
                // low-latency is required, not just faster: the default receive mode of driver
                // 0.9.8.1 can crash Windows (usbip-win2 issue 209).
                var (code, output) = Run("--tcp-port", $"{_server.Port}", "attach", "--remote", "127.0.0.1",
                    "--bus-id", UsbMicServer.BusId, "--once", "--terse", "--receive-mode", "low-latency");
                if (code == 0)
                {
                    _hubPort = output.Trim();
                    Log.Write($"Virtual mic plugged in (port {_hubPort})");
                }
                else
                {
                    waitMs = 5000;
                    Log.Write($"Cannot plug in the virtual mic (code {code}): {output.Trim()}");
                }
            }
            catch (Exception ex)
            {
                waitMs = 5000;
                Log.Write($"Virtual mic: {ex.Message}");
            }
        }
    }

    private static (int, string) Run(params string[] args)
    {
        var info = new ProcessStartInfo(Tool, args)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        using Process p = Process.Start(info)!;
        Task<string> error = p.StandardError.ReadToEndAsync();
        Task<string> output = p.StandardOutput.ReadToEndAsync();
        if (!p.WaitForExit(10_000)) { p.Kill(); return (-1, "timed out"); }
        return (p.ExitCode, output.Result + error.Result);
    }

    public void Dispose()
    {
        _stop.Set();
        _thread.Join(11_000);
        // Unplug properly while the server still answers, so apps and the driver can finish cleanly.
        if (_server.Connected && int.TryParse(_hubPort, out _))
        {
            try { Run("detach", "--port", _hubPort!); } catch (Exception ex) { Log.Write($"Unplugging: {ex.Message}"); }
        }
        _server.Dispose();
    }
}
