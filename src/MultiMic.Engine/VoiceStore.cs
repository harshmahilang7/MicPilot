using System.ComponentModel;
using System.Runtime.InteropServices;

namespace MultiMic.Engine;

/// <summary>
/// The few seconds of the registered voice, encrypted by Windows so that only this Windows user on
/// this PC can read them. The recognition needs the sound itself each time it starts.
/// </summary>
public static unsafe partial class VoiceStore
{
    public static void Save(string path, float[] voice)
    {
        var pcm = new short[voice.Length];
        for (int i = 0; i < pcm.Length; i++) pcm[i] = (short)(Math.Clamp(voice[i], -1, 1) * short.MaxValue);
        byte[] data = Convert(MemoryMarshal.AsBytes(pcm.AsSpan()), protect: true);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllBytes(path + ".tmp", data);
        File.Move(path + ".tmp", path, overwrite: true);
    }

    /// <summary>Null when there is none or it cannot be read.</summary>
    public static float[]? Load(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            byte[] data = Convert(File.ReadAllBytes(path), protect: false);
            return [.. MemoryMarshal.Cast<byte, short>(data).ToArray().Select(s => s / (float)short.MaxValue)];
        }
        catch (Exception ex) when (ex is IOException or Win32Exception or UnauthorizedAccessException)
        {
            Log.Write($"The registered voice cannot be read: {ex.Message}");
            return null;
        }
    }

    /// <summary>Encrypted for this Windows user, like the voice.</summary>
    public static byte[] Protect(byte[] data) => Convert(data, protect: true);
    public static byte[] Unprotect(byte[] data) => Convert(data, protect: false);

    private static byte[] Convert(ReadOnlySpan<byte> data, bool protect)
    {
        const int noPrompt = 1;
        fixed (byte* p = data)
        {
            Blob input = new() { Length = data.Length, Data = (nint)p }, output;
            int ok = protect ? CryptProtectData(&input, 0, 0, 0, 0, noPrompt, &output) : CryptUnprotectData(&input, 0, 0, 0, 0, noPrompt, &output);
            if (ok == 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
            try { return new ReadOnlySpan<byte>((void*)output.Data, output.Length).ToArray(); }
            finally { LocalFree(output.Data); }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Blob { public int Length; public nint Data; }

    [LibraryImport("crypt32", SetLastError = true)] private static partial int CryptProtectData(Blob* input, nint name, nint entropy, nint reserved, nint prompt, int flags, Blob* output);
    [LibraryImport("crypt32", SetLastError = true)] private static partial int CryptUnprotectData(Blob* input, nint name, nint entropy, nint reserved, nint prompt, int flags, Blob* output);
    [LibraryImport("kernel32")] private static partial nint LocalFree(nint memory);
}
