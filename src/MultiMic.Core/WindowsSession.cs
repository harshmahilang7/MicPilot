using System.Runtime.InteropServices;

namespace MultiMic.Core;

/// <summary>Windows ends programs one by one when the PC is turned off; none may be started again then.</summary>
public static partial class WindowsSession
{
    public static bool Ending => GetSystemMetrics(0x2000) != 0;

    /// <summary>
    /// A program that cannot start because the PC is being turned off shows no message. Programs
    /// started by this one take it over.
    /// </summary>
    public static void NoErrorBoxes() => SetErrorMode(0x0001 | 0x0002); // no critical error box, no crash box

    /// <summary>
    /// Hands back what was only needed for starting or for a moment ago. For programs that then do
    /// little for a long time; what they do need comes back by itself within microseconds.
    /// </summary>
    public static void GiveBackMemory()
    {
        GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        SetProcessWorkingSetSize(-1, -1, -1);
    }

    [LibraryImport("kernel32")] private static partial int SetProcessWorkingSetSize(nint process, nint least, nint most);
    [LibraryImport("user32")] private static partial int GetSystemMetrics(int index);
    [LibraryImport("kernel32")] private static partial uint SetErrorMode(uint mode);
}
