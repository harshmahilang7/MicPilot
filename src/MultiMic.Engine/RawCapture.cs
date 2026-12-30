using System.Reflection;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;

namespace MultiMic.Engine;

/// <summary>
/// Asks Windows for a mic's sound without the noise suppression and gain it adds by default.
/// That gives less delay and an honest signal for choosing the best mic.
/// </summary>
public static class RawCapture
{
    /// <summary>Call before recording starts. False when this mic does not support it; it then works as usual.</summary>
    public static bool TryEnable(WasapiCapture capture)
    {
        try
        {
            const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Instance; // NAudio has no public way
            object? client = typeof(WasapiCapture).GetField("audioClient", hidden)?.GetValue(capture);
            object? com = client is null ? null : typeof(AudioClient).GetField("audioClientInterface", hidden)?.GetValue(client);
            var properties = new ClientProperties { Size = Marshal.SizeOf<ClientProperties>(), Options = 1 /* raw */ };
            return com is IAudioClient2 v2 && v2.SetClientProperties(ref properties) >= 0;
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException) { return false; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ClientProperties { public int Size, Offload, Category, Options; }

    // Only SetClientProperties is used; the others keep its place in the table.
    [ComImport, Guid("726778CD-F60A-4EDA-82DE-E47610CD78AA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioClient2
    {
        void M1(); void M2(); void M3(); void M4(); void M5(); void M6(); void M7(); void M8(); void M9(); void M10(); void M11(); void M12();
        void IsOffloadCapable();
        [PreserveSig] int SetClientProperties(ref ClientProperties properties);
    }
}
