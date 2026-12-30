using System.Runtime.InteropServices;

namespace MultiMic.Core;

public enum LookChoice { Windows, Light, Dark }

public static partial class Look
{
    public static bool IsLight(LookChoice choice) => choice == LookChoice.Light || choice == LookChoice.Windows && WindowsIsLight();

    private static bool WindowsIsLight()
    {
        uint value = 1, size = 4;
        return RegGetValueW(unchecked((nint)0x80000001), @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 0x10, 0, ref value, ref size) != 0 || value != 0;
    }

    [LibraryImport("advapi32", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int RegGetValueW(nint key, string path, string name, uint flags, nint type, ref uint value, ref uint size);
}
