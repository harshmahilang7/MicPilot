namespace MultiMic.Core;

/// <summary>Everything inside MultiMic is 48 kHz mono float, in 10 ms frames.</summary>
public static class AudioFormat
{
    public const int SampleRate = 48000;
    public const int FrameSamples = 480;
    public const double FrameMs = 10;
}
