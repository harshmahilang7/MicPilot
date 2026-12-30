using MultiMic.Core;
using WebRtcVadSharp;

namespace MultiMic.Engine;

public sealed class WebRtcVoiceDetector : IVoiceDetector
{
    private readonly WebRtcVad _vad = new()
    {
        SampleRate = SampleRate.Is48kHz,
        FrameLength = FrameLength.Is10ms,
        OperatingMode = OperatingMode.VeryAggressive,
    };
    private readonly short[] _pcm = new short[AudioFormat.FrameSamples];

    public bool IsSpeech(ReadOnlySpan<float> frame)
    {
        for (int i = 0; i < _pcm.Length; i++)
            _pcm[i] = (short)(Math.Clamp(frame[i], -1f, 1f) * short.MaxValue);
        return _vad.HasSpeech(_pcm);
    }

    public void Dispose() => _vad.Dispose();
}
