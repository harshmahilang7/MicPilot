using System.ComponentModel;
using System.Diagnostics;
using MultiMic.Core;

namespace MultiMic.Engine;

/// <summary>
/// The tray program starts the engine again when that fails; this does the same the other way round.
/// Waits without using the processor. After the user's own Quit the engine ends too, so nothing comes back.
/// </summary>
public static class TrayGuard
{
    public static void Watch(int tray, WaitHandle quit)
    {
        string program = Path.Combine(AppContext.BaseDirectory, "MultiMic.exe");
        if (!File.Exists(program)) return;
        new Thread(() =>
        {
            var started = new Queue<long>();
            while (true)
            {
                try { using Process p = Process.GetProcessById(tray); p.WaitForExit(); }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception) { } // gone already
                if (quit.WaitOne(3000) || WindowsSession.Ending) return;
                Process[] others = Process.GetProcessesByName("MultiMic");
                int? found = others.FirstOrDefault()?.Id;
                foreach (Process p in others) p.Dispose();
                if (found is { } id) { tray = id; continue; } // an update, or started by the user
                // Not for ever: if it fails again and again, something is really wrong.
                while (started.Count > 0 && Environment.TickCount64 - started.Peek() > 600_000) started.Dequeue();
                if (started.Count >= 5) { Log.Write("The tray icon keeps failing; not started again"); return; }
                started.Enqueue(Environment.TickCount64);
                Log.Write("The tray icon was gone; started again");
                try { using Process? p = Process.Start(SmallMemory.Use(new ProcessStartInfo(program))); if (p is null) return; tray = p.Id; }
                catch (Win32Exception ex) { Log.Write($"Tray icon: {ex.Message}"); return; }
            }
        }) { IsBackground = true, Name = "Tray guard" }.Start();
    }
}
