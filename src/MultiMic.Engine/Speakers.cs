using System.Diagnostics;
using System.Runtime.InteropServices;
using MultiMic.Core;

namespace MultiMic.Engine;

/// <summary>Listens to what the PC plays while a microphone is open, for <see cref="EchoCanceller"/>. Nothing of it is kept.</summary>
public sealed class Speakers : IDisposable
{
    private static volatile PlayedSound? _sound;
    private OthersCapture? _capture;

    /// <summary>Where each microphone keeps what it learned of the room.</summary>
    public static string? Folder { get; set; }

    public static void Remember(string mic, EchoCanceller echo)
    {
        if (Folder is null || echo.Save() is not { } room) return;
        try { Directory.CreateDirectory(Folder); File.WriteAllBytes(Place(mic), room); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Write($"Room: {ex.Message}"); }
    }

    public static void Recall(string mic, EchoCanceller echo)
    {
        if (Folder is null) return;
        try { if (File.Exists(Place(mic))) echo.Load(File.ReadAllBytes(Place(mic))); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Write($"Room: {ex.Message}"); }
    }

    private static string Place(string mic) => Path.Combine(Folder!, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(mic)))[..16] + ".room");
    private long _triedAt = -60_000;

    /// <summary>Null while it is off.</summary>
    public static PlayedSound? Sound => _sound;
    public static double Now => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

    /// <summary>Called again and again; opens and closes as needed.</summary>
    public void Set(bool on)
    {
        if (on == (_capture is not null)) return;
        if (!on) { Dispose(); return; }
        if (Environment.TickCount64 - _triedAt < 10_000) return;
        _triedAt = Environment.TickCount64;
        try
        {
            var sound = new PlayedSound();
            _capture = new OthersCapture(s => sound.Write(s, Now));
            _sound = sound;
        }
        catch (Exception ex) when (ex is COMException or TimeoutException or InvalidCastException or NotSupportedException) { Log.Write($"Cannot listen to the speakers: {ex.Message}"); }
    }

    public void Dispose()
    {
        _sound = null;
        _capture?.Dispose();
        _capture = null;
        _triedAt = -60_000;
    }
}
