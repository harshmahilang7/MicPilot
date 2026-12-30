using System.Runtime.InteropServices;

namespace MultiMic.Window;

internal static class RecycleBin
{
    /// <summary>False when Windows would not do it, for example because another app has the file open.</summary>
    public static bool Move(string file)
    {
        const ushort undo = 0x40, noQuestion = 0x10, silent = 0x4, noError = 0x400;
        var what = new Operation { Do = 3, From = file + "\0\0", Flags = undo | noQuestion | silent | noError };
        return SHFileOperationW(ref what) == 0 && !what.Stopped && !System.IO.File.Exists(file);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Operation
    {
        public nint Window;
        public uint Do;
        [MarshalAs(UnmanagedType.LPWStr)] public string From;
        [MarshalAs(UnmanagedType.LPWStr)] public string? To;
        public ushort Flags;
        [MarshalAs(UnmanagedType.Bool)] public bool Stopped;
        public nint Names;
        [MarshalAs(UnmanagedType.LPWStr)] public string? Title;
    }

    [DllImport("shell32", CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern int SHFileOperationW(ref Operation what);
}
