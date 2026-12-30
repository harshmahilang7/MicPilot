using System.Diagnostics;
using System.Runtime.InteropServices;
using MultiMic.Core;

namespace MultiMic.Engine;

/// <summary>Real-time 10 ms ticks, precise without raising the timer rate of the whole PC.</summary>
public sealed partial class AudioClock : IDisposable
{
    private readonly nint _timer = CreateWaitableTimerExW(0, 0, 2 /* high resolution */, 0x1F0003);
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private long _ticks;

    /// <summary>Waits for the next tick. After a long pause such as sleep, the gap is skipped.</summary>
    public void WaitNext()
    {
        _ticks++;
        double waitMs = _ticks * AudioFormat.FrameMs - _clock.Elapsed.TotalMilliseconds;
        if (waitMs < -500) _ticks = (long)(_clock.Elapsed.TotalMilliseconds / AudioFormat.FrameMs);
        if (waitMs <= 0) return;
        long due = -(long)(waitMs * 10_000);
        if (_timer != 0 && SetWaitableTimer(_timer, in due, 0, 0, 0, 0) != 0) _ = WaitForSingleObject(_timer, 100);
        else Thread.Sleep((int)Math.Ceiling(waitMs));
    }

    public void Dispose() { if (_timer != 0) _ = CloseHandle(_timer); }

    [LibraryImport("kernel32.dll")] private static partial nint CreateWaitableTimerExW(nint security, nint name, uint flags, uint access);
    [LibraryImport("kernel32.dll")] private static partial int SetWaitableTimer(nint timer, in long due, int period, nint callback, nint arg, int resume);
    [LibraryImport("kernel32.dll")] private static partial uint WaitForSingleObject(nint handle, uint ms);
    [LibraryImport("kernel32.dll")] private static partial int CloseHandle(nint handle);
}
