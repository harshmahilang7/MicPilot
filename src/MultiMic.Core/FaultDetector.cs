namespace MultiMic.Core;

/// <summary>
/// Flags sustained clipping and crackling. A silent mic is not a fault: a flipped-up boom
/// looks exactly like that. A stalled stream is detected by the capture layer.
/// </summary>
public sealed class FaultDetector
{
    private const int WindowFrames = 100;          // 1 s
    private const int BadFramesForFault = 20;      // 200 ms of bad audio inside the window
    private const int CleanFramesToRecover = 300;  // 3 s
    private const float ClipLevel = 0.985f;
    private const float JumpLevel = 0.6f;          // real speech at 48 kHz never steps this far

    private readonly bool[] _window = new bool[WindowFrames];
    private int _index, _bad, _clean;
    private bool _faulty;

    public bool Process(ReadOnlySpan<float> frame)
    {
        int clipped = 0, jumps = 0;
        float previous = frame.Length > 0 ? frame[0] : 0;
        foreach (float s in frame)
        {
            if (Math.Abs(s) >= ClipLevel) clipped++;
            if (Math.Abs(s - previous) >= JumpLevel) jumps++;
            previous = s;
        }

        bool bad = clipped > frame.Length / 20 || jumps > 0;
        if (_window[_index]) _bad--;
        _window[_index] = bad;
        if (bad) _bad++;
        _index = (_index + 1) % WindowFrames;

        _clean = bad ? 0 : _clean + 1;
        if (_bad >= BadFramesForFault) _faulty = true;
        else if (_clean >= CleanFramesToRecover) _faulty = false;
        return _faulty;
    }
}
