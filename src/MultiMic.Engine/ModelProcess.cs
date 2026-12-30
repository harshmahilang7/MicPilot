using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;

namespace MultiMic.Engine;

/// <summary>A model server of our own on this PC: started, reached with a secret key, and always ended with us.</summary>
public sealed partial class ModelProcess : IDisposable
{
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(120) };
    private readonly string _key = Guid.NewGuid().ToString("N"), _name;
    private readonly int _port = FreePort();
    private readonly KillWithParent _job = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly Process _process;
    private volatile bool _failed;

    /// <param name="args">{port} and {key} are filled in.</param>
    public ModelProcess(string file, params string[] args)
    {
        _name = Path.GetFileName(file);
        var info = new ProcessStartInfo(file) { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = Path.GetDirectoryName(file) };
        foreach (string a in args) info.ArgumentList.Add(a.Replace("{port}", $"{_port}").Replace("{key}", _key));
        _process = Process.Start(info)!;
        _job.Add(_process);
        _process.OutputDataReceived += (_, _) => { };
        _process.ErrorDataReceived += (_, _) => { };
        _process.BeginOutputReadLine();
        _process.BeginErrorReadLine();
        _process.EnableRaisingEvents = true;
        _process.Exited += (_, _) => { if (!_stop.IsCancellationRequested) { _failed = true; Log.Write($"{_name} stopped by itself"); } };
    }

    public bool Failed => _failed;

    public async Task HealthyAsync()
    {
        for (int i = 0; i < 300 && !_failed; i++)
        {
            try { if ((await _http.GetAsync($"http://127.0.0.1:{_port}/health", _stop.Token)).IsSuccessStatusCode) return; }
            catch (HttpRequestException) { }
            await Task.Delay(200, _stop.Token);
        }
        throw new TimeoutException($"{_name} did not load");
    }

    public async Task<HttpResponseMessage> PostAsync(string path, HttpContent content, CancellationToken stop)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{_port}{path}") { Content = content };
        request.Headers.Authorization = new("Bearer", _key);
        HttpResponseMessage r = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stop);
        if (r.IsSuccessStatusCode) return r;
        string why = await r.Content.ReadAsStringAsync(stop);
        r.Dispose();
        throw new HttpRequestException($"{path}: {(int)r.StatusCode} {why[..Math.Min(200, why.Length)]}");
    }

    /// <summary>Averages neighbours, which is enough of a filter for speech.</summary>
    public static float[] Down(float[] s, int factor)
    {
        var r = new float[s.Length / factor];
        for (int i = 0; i < r.Length; i++) { float sum = 0; for (int k = 0; k < factor; k++) sum += s[i * factor + k]; r[i] = sum / factor; }
        return r;
    }

    public static byte[] Wav(float[] s, int rate)
    {
        using var m = new MemoryStream();
        using var w = new BinaryWriter(m, Encoding.ASCII);
        w.Write("RIFF"u8); w.Write(36 + s.Length * 2); w.Write("WAVEfmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1);
        w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16); w.Write("data"u8); w.Write(s.Length * 2);
        foreach (float x in s) w.Write((short)(Math.Clamp(x, -1, 1) * 32767));
        w.Flush();
        return m.ToArray();
    }

    private static int FreePort()
    {
        using var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        return ((IPEndPoint)l.LocalEndpoint).Port;
    }

    public void Dispose()
    {
        if (_stop.IsCancellationRequested) return;
        _stop.Cancel();
        try { _process.Kill(); } catch (Exception) { /* already gone */ }
        _job.Dispose();
    }

    /// <summary>A Windows job: its processes end when this one does, also after a crash.</summary>
    private sealed partial class KillWithParent : IDisposable
    {
        private readonly nint _handle = CreateJobObjectW(0, 0);

        public unsafe KillWithParent()
        {
            var limits = new byte[144]; // JOBOBJECT_EXTENDED_LIMIT_INFORMATION on x64
            BitConverter.TryWriteBytes(limits.AsSpan(16), 0x2000); // LimitFlags = KILL_ON_JOB_CLOSE
            fixed (byte* p = limits) SetInformationJobObject(_handle, 9, (nint)p, (uint)limits.Length);
        }

        public void Add(Process p) => AssignProcessToJobObject(_handle, p.Handle);
        public void Dispose() => CloseHandle(_handle);

        [LibraryImport("kernel32")] private static partial nint CreateJobObjectW(nint security, nint name);
        [LibraryImport("kernel32")] private static partial int SetInformationJobObject(nint job, int kind, nint info, uint size);
        [LibraryImport("kernel32")] private static partial int AssignProcessToJobObject(nint job, nint process);
        [LibraryImport("kernel32")] private static partial int CloseHandle(nint handle);
    }
}
