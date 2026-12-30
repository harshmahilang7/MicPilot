using System.Runtime.InteropServices;
using MultiMic.Core;

namespace MultiMic.Engine;

/// <summary>RNNoise, a small neural network by Xiph that keeps speech and removes everything else. Runs on this PC only.</summary>
public sealed partial class RnNoise : INoiseSuppressor, IDisposable
{
    private nint _state = Create(0);

    /// <summary>Null when the library cannot be loaded, so the app still works without it.</summary>
    public static RnNoise? TryCreate()
    {
        try { return new RnNoise(); }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            Log.Write($"Noise suppression unavailable: {ex.Message}");
            return null;
        }
    }

    public unsafe void Process(Span<float> frame)
    {
        if (_state == 0 || frame.Length != AudioFormat.FrameSamples) return;
        foreach (ref float s in frame) s *= short.MaxValue; // RNNoise works in 16-bit scale
        fixed (float* p = frame) ProcessFrame(_state, p, p);
        foreach (ref float s in frame) s /= short.MaxValue;
    }

    public void Dispose()
    {
        if (_state != 0) Destroy(_state);
        _state = 0;
    }

    [LibraryImport("rnnoise", EntryPoint = "rnnoise_create")] private static partial nint Create(nint model);
    [LibraryImport("rnnoise", EntryPoint = "rnnoise_destroy")] private static partial void Destroy(nint state);
    [LibraryImport("rnnoise", EntryPoint = "rnnoise_process_frame")] private static unsafe partial float ProcessFrame(nint state, float* output, float* input);
}
