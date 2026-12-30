using System.Runtime.InteropServices;

namespace MultiMic.Engine;

/// <summary>
/// Passive keyboard and mouse listening through Windows Raw Input. Unlike a global hook it
/// cannot delay or block input, which matters in games. The mouse is only listened to when
/// asked, because a gaming mouse sends thousands of messages per second.
/// </summary>
public sealed partial class RawInput : IDisposable
{
    private const uint WmInput = 0x00FF, WmApply = 0x8001, WmQuit = 0x0012;
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _ready = new();
    private nint _window;
    private uint _threadId;
    private volatile bool _keyboard, _mouse;

    /// <summary>Virtual key and whether it went down. Mouse buttons use their virtual keys. Raised on the input thread.</summary>
    public event Action<int, bool>? Key;
    /// <summary>Wheel movement, 120 per notch. Raised on the input thread.</summary>
    public event Action<int>? Wheel;

    public RawInput()
    {
        _thread = new Thread(Loop) { IsBackground = true, Name = "Raw input" };
        _thread.Start();
        _ready.Wait();
    }

    public void Listen(bool keyboard, bool mouse)
    {
        if (keyboard == _keyboard && mouse == _mouse) return;
        _keyboard = keyboard;
        _mouse = mouse;
        PostThreadMessageW(_threadId, WmApply, 0, 0);
    }

    public static bool IsDown(int key) => (GetAsyncKeyState(key) & 0x8000) != 0;

    private void Loop()
    {
        _threadId = GetCurrentThreadId();
        _window = CreateWindowExW(0, "STATIC", null, 0, 0, 0, 0, 0, -3 /* message-only */, 0, 0, 0);
        PeekMessageW(out _, 0, 0, 0, 0); // creates the message queue before others post to it
        _ready.Set();
        while (GetMessageW(out Msg msg, 0, 0, 0) > 0)
        {
            try
            {
                if (msg.Message == WmInput) Handle(msg.LParam);
                else if (msg.Message == WmApply) Apply();
            }
            catch (Exception ex) { Log.Write($"Input: {ex.Message}"); }
            DispatchMessageW(in msg);
        }
        DestroyWindow(_window);
    }

    private void Apply()
    {
        Register(6, _keyboard);
        Register(2, _mouse);
    }

    private void Register(ushort usage, bool on)
    {
        var device = new RawDevice { Page = 1, Usage = usage, Flags = on ? 0x100u : 0x1u, Window = on ? _window : 0 };
        if (!RegisterRawInputDevices(in device, 1, (uint)Marshal.SizeOf<RawDevice>()) && on)
            Log.Write($"Cannot listen to input device {usage}: error {Marshal.GetLastPInvokeError()}");
    }

    private void Handle(nint input)
    {
        Span<byte> data = stackalloc byte[128];
        uint size = (uint)data.Length;
        uint read = GetRawInputData(input, 0x10000003, ref MemoryMarshal.GetReference(data), ref size, 24);
        if (read == uint.MaxValue || read < 32) return;

        uint type = MemoryMarshal.Read<uint>(data);
        ReadOnlySpan<byte> body = data[24..];
        if (type == 1)
        {
            int vk = MemoryMarshal.Read<ushort>(body[6..]);
            bool up = (MemoryMarshal.Read<ushort>(body[2..]) & 1) != 0;
            if (vk is > 0 and < 255) Key?.Invoke(vk, !up);
        }
        else if (type == 0)
        {
            ushort flags = MemoryMarshal.Read<ushort>(body[4..]);
            if (flags == 0) return; // plain movement
            short extra = MemoryMarshal.Read<short>(body[6..]);
            if ((flags & 0x0010) != 0) Key?.Invoke(4, true);
            if ((flags & 0x0020) != 0) Key?.Invoke(4, false);
            if ((flags & 0x0100) != 0) Key?.Invoke(extra == 1 ? 5 : 6, true);
            if ((flags & 0x0200) != 0) Key?.Invoke(extra == 1 ? 5 : 6, false);
            if ((flags & 0x0400) != 0) Wheel?.Invoke(extra);
        }
    }

    public void Dispose()
    {
        PostThreadMessageW(_threadId, WmQuit, 0, 0);
        _thread.Join(1000);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Msg { public nint Window; public uint Message; public nint WParam, LParam; public uint Time; public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawDevice { public ushort Page, Usage; public uint Flags; public nint Window; }

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateWindowExW(uint exStyle, string cls, string? name, uint style, int x, int y, int w, int h, nint parent, nint menu, nint instance, nint param);
    [LibraryImport("user32.dll")] private static partial int DestroyWindow(nint window);
    [LibraryImport("user32.dll")] private static partial int GetMessageW(out Msg msg, nint window, uint min, uint max);
    [LibraryImport("user32.dll")] private static partial int PeekMessageW(out Msg msg, nint window, uint min, uint max, uint remove);
    [LibraryImport("user32.dll")] private static partial nint DispatchMessageW(in Msg msg);
    [LibraryImport("user32.dll")] private static partial int PostThreadMessageW(uint thread, uint msg, nint w, nint l);
    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool RegisterRawInputDevices(in RawDevice device, uint count, uint size);
    [LibraryImport("user32.dll")] private static partial uint GetRawInputData(nint input, uint command, ref byte data, ref uint size, uint headerSize);
    [LibraryImport("user32.dll")] private static partial short GetAsyncKeyState(int key);
    [LibraryImport("kernel32.dll")] private static partial uint GetCurrentThreadId();
}
