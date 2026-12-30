using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace MultiMic.Engine;

/// <summary>
/// "MultiMic Camera": meeting apps choose it once and keep it. While one uses it, a small program
/// hands it the picture of the real camera; when the camera is off that program is ended, so the
/// real camera is released (its light goes out) and the app gets a black picture instead of an error.
/// Costs nothing while no app uses it.
/// </summary>
public sealed partial class CameraFeeder : IDisposable
{
    private const string Clsid = @"Software\Classes\CLSID\{6B0A5B0E-3C39-4C0B-9A0F-2F6C1D9B7E41}";
    private const string SharedName = @"Global\MultiMicCamera";
    private readonly ManualResetEvent _stop = new(false);
    private readonly AutoResetEvent _changed = new(false);
    private readonly Thread _thread;
    private volatile bool _off, _inUse, _reading;

    public CameraFeeder(bool off)
    {
        _off = off;
        _thread = new Thread(Work) { IsBackground = true, Name = "Camera" };
        _thread.Start();
    }

    public static string Program => Path.Combine(AppContext.BaseDirectory, "MultiMic.Camera.exe");

    public static bool Installed
    {
        get { using RegistryKey? key = Registry.LocalMachine.OpenSubKey(Clsid); return key is not null && File.Exists(Program); }
    }

    public bool Off { get => _off; set { _off = value; _changed.Set(); } }

    /// <summary>Waits until the real camera is no longer read and Windows has closed it.</summary>
    public void WaitReleased()
    {
        for (int i = 0; i < 60 && _reading; i++) Thread.Sleep(50);
        Thread.Sleep(1500);
    }
    /// <summary>An app is showing MultiMic Camera.</summary>
    public bool InUse => _inUse;

    private void Work()
    {
        Process? reader = null;
        long startedAt = -10_000;
        WaitHandle[] events = [_stop, _changed];
        // So that apps are offered what this camera can do already the first time.
        if (Installed && !_off)
            try { Process.Start(new ProcessStartInfo(Program, "--modes") { UseShellExecute = false, CreateNoWindow = true })?.Dispose(); }
            catch (System.ComponentModel.Win32Exception ex) { Log.Write($"Camera: {ex.Message}"); }
        while (WaitHandle.WaitAny(events, 400) != 0)
        {
            try
            {
                if (reader?.HasExited == true) { reader.Dispose(); reader = null; }
                _reading = reader is not null;
                _inUse = Wanted();
                if (_off || !_inUse) { if (_off && reader is not null) { End(ref reader); _reading = false; } continue; } // unused, it ends by itself
                if (reader is not null || Environment.TickCount64 - startedAt < 1500) continue;
                startedAt = Environment.TickCount64;
                _reading = true;
                reader = Process.Start(new ProcessStartInfo(Program, "--run") { UseShellExecute = false, CreateNoWindow = true });
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { Log.Write($"Camera: {ex.Message}"); }
        }
        if (reader is not null) End(ref reader);
    }

    private static void End(ref Process? reader)
    {
        try { reader!.Kill(); reader.WaitForExit(2000); } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { /* it has ended */ }
        reader?.Dispose();
        reader = null;
    }

    /// <summary>The camera source writes the time whenever an app asks it for pictures.</summary>
    private static bool Wanted()
    {
        const uint read = 4;
        nint mapping = OpenFileMappingW(read, 0, SharedName);
        if (mapping == 0) return false;
        nint view = MapViewOfFile(mapping, read, 0, 0, 4096);
        long at = view == 0 ? 0 : Marshal.ReadInt64(view, 8);
        if (view != 0) UnmapViewOfFile(view);
        CloseHandle(mapping);
        return at != 0 && Environment.TickCount64 - at < 2000;
    }

    public void Dispose()
    {
        _stop.Set();
        _thread.Join(3000);
    }

    [LibraryImport("kernel32", StringMarshalling = StringMarshalling.Utf16)] private static partial nint OpenFileMappingW(uint access, int inherit, string name);
    [LibraryImport("kernel32")] private static partial nint MapViewOfFile(nint mapping, uint access, uint high, uint low, nuint bytes);
    [LibraryImport("kernel32")] private static partial int UnmapViewOfFile(nint view);
    [LibraryImport("kernel32")] private static partial int CloseHandle(nint handle);
}
