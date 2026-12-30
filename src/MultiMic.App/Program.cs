using MultiMic.Core;
namespace MultiMic.App;

internal static class Program
{
    [STAThread] // file dialogs hang without it
    private static void Main(string[] args)
    {
        if (args.Contains("--quit")) { Quit(args.Contains("--keep-mic")); return; }
        if (SmallMemory.StartAgain(args)) return;
        using var single = new Mutex(true, @"Local\MultiMic.App", out bool first);
        if (!first) return;

        Core.WindowsSession.NoErrorBoxes();
        Application.EnableVisualStyles();
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.SetColorMode(SystemColorMode.System);
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => Note(e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Note(e.ExceptionObject); // the tray must survive; audio is in another process
        int at = Array.IndexOf(args, "--settings");
        Application.Run(new TrayApp(at >= 0 && at + 1 < args.Length ? args[at + 1] : null, args.Contains("--muted"), args.Contains("--open-settings"),
            Array.IndexOf(args, "--get") is >= 0 and var g && g + 1 < args.Length ? args[g + 1].Split(',', StringSplitOptions.RemoveEmptyEntries) : null));
    }

    /// <summary>Why something failed, in the engine's log.</summary>
    private static void Note(object what)
    {
        try { File.AppendAllText(Path.Combine(Path.GetDirectoryName(Settings.DefaultPath)!, "log.txt"), $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}  The tray icon failed: {what}{Environment.NewLine}"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>For the setup: ends every part, wherever it was started from. The engine ends by itself, so that no microphone stays muted.</summary>
    /// <param name="keepMic">For an update: the microphone stays plugged in, so that a call does not fall back to another one.</param>
    private static void Quit(bool keepMic)
    {
        foreach (string name in new[] { "MultiMic", "MultiMic.Window" }) End(name); // first the tray, it would start the engine again
        try
        {
            using var pipe = new System.IO.Pipes.NamedPipeClientStream(".", "MultiMic.Engine", System.IO.Pipes.PipeDirection.InOut);
            pipe.Connect(500);
            pipe.Write(keepMic ? "{\"Name\":\"quit\",\"Value\":\"keepMic\"}\n"u8 : "{\"Name\":\"quit\"}\n"u8);
            pipe.Flush();
            for (int i = 0; i < 60 && System.Diagnostics.Process.GetProcessesByName("MultiMic.Engine").Length > 0; i++) Thread.Sleep(100);
        }
        catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException) { } // not running
        foreach (string name in new[] { "MultiMic.Engine", "MultiMic.Voice", "MultiMic.Camera" }) End(name);
        if (!keepMic) End("MultiMic.Mic");
    }

    private static void End(string name)
    {
        foreach (System.Diagnostics.Process p in System.Diagnostics.Process.GetProcessesByName(name))
        {
            using (p)
            {
                if (p.Id == Environment.ProcessId) continue;
                try { p.Kill(); p.WaitForExit(3000); }
                catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { } // already gone, or another user's
            }
        }
    }
}
