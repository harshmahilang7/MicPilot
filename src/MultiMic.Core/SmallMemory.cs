using System.Diagnostics;

namespace MultiMic.Core;

/// <summary>
/// .NET sets room aside for new objects according to the processor's cache: with 36 MB of cache each
/// program kept some 15 MB it never needed. The size can only be told from outside, before a program
/// starts; programs started by this one inherit it. Measured: no slower.
/// </summary>
public static class SmallMemory
{
    private const string Name = "DOTNET_GCgen0size", Room = "0x100000"; // 1 MB

    public static bool Set => Environment.GetEnvironmentVariable(Name) is not null;

    public static ProcessStartInfo Use(ProcessStartInfo start)
    {
        start.UseShellExecute = false;
        start.Environment[Name] = Room;
        return start;
    }

    /// <summary>Starts this program again with little memory. False when it runs like that already, or cannot.</summary>
    public static bool StartAgain(string[] args)
    {
        if (Set || Environment.ProcessPath is not { } self) return false;
        try { using Process? p = Process.Start(Use(new ProcessStartInfo(self, args))); return p is not null; }
        catch (System.ComponentModel.Win32Exception) { return false; }
    }
}
