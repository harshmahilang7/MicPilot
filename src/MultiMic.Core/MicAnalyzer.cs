namespace MultiMic.Core;

public interface IVoiceDetector : IDisposable
{
    /// <summary>True when the 10 ms frame sounds like speech.</summary>
    bool IsSpeech(ReadOnlySpan<float> frame);
}

public readonly record struct FrameStats(float RmsDb, float NoiseFloorDb, bool IsVoice, bool IsFaulty)
{
    public float SnrDb => RmsDb - NoiseFloorDb;
}

/// <summary>Turns the frames of one mic into level, noise floor, voice and fault information.</summary>
public sealed class MicAnalyzer(IVoiceDetector detector)
{
    public const float SilenceDb = -100f;
    private const float LowestFloorDb = -95f;
    private const float NothingDb = -96f;
    private const float FloorRiseDbPerFrame = 0.01f; // 1 dB per second
    private const float MinVoiceSnrDb = 8f;

    private readonly FaultDetector _faults = new();
    private float _floorDb = -50f;

    public FrameStats Process(ReadOnlySpan<float> frame)
    {
        double sum = 0;
        foreach (float s in frame) sum += s * s;
        float rmsDb = ToDb(Math.Sqrt(sum / Math.Max(1, frame.Length)));

        // Falls quickly to the room noise, rises slowly so speech does not raise it much.
        // Digital silence, as from a hardware mute, says nothing about the room. Learning from it
        // would make ordinary hiss look like a huge signal the moment the mic is unmuted.
        if (rmsDb > NothingDb)
            _floorDb = rmsDb < _floorDb
                ? _floorDb + (rmsDb - _floorDb) * 0.3f
                : Math.Min(rmsDb, _floorDb + FloorRiseDbPerFrame);
        _floorDb = Math.Max(_floorDb, LowestFloorDb);

        bool speech = detector.IsSpeech(frame);
        bool voice = speech && rmsDb - _floorDb >= MinVoiceSnrDb;
        return new FrameStats(rmsDb, _floorDb, voice, _faults.Process(frame));
    }

    private static float ToDb(double amplitude) =>
        amplitude <= 1e-5 ? SilenceDb : (float)(20 * Math.Log10(amplitude));
}
