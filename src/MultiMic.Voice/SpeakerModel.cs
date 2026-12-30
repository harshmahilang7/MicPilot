using System.Runtime.InteropServices;

namespace MultiMic.Voice;

/// <summary>CAM++: turns a piece of speech into numbers describing who is speaking. On this PC only.</summary>
public sealed unsafe partial class SpeakerModel : IDisposable
{
    private const string Library = "sherpa-onnx-c-api";
    private nint _extractor;
    private readonly int _size;

    public SpeakerModel(string path)
    {
        nint model = Marshal.StringToCoTaskMemUTF8(path), provider = Marshal.StringToCoTaskMemUTF8("cpu");
        try
        {
            var config = new Config { Model = model, Threads = 1, Provider = provider };
            _extractor = Create(&config);
        }
        finally { Marshal.FreeCoTaskMem(model); Marshal.FreeCoTaskMem(provider); }
        if (_extractor == 0) throw new InvalidOperationException("The speaker model could not be loaded");
        _size = Dim(_extractor);
    }

    /// <summary>Unit length, so two results compare with <see cref="Match"/>. Null when the piece is too short.</summary>
    public float[]? Describe(ReadOnlySpan<float> samples)
    {
        nint stream = CreateStream(_extractor);
        try
        {
            fixed (float* p = samples) Accept(stream, VoiceIsolator.SampleRate, p, samples.Length);
            Finished(stream);
            if (IsReady(_extractor, stream) == 0) return null;
            float* result = Compute(_extractor, stream);
            if (result == null) return null;
            try { return Unit(new ReadOnlySpan<float>(result, _size).ToArray()); }
            finally { DestroyResult(result); }
        }
        finally { DestroyStream(stream); }
    }

    /// <summary>1 is the same voice, around 0 is unrelated.</summary>
    public static double Match(float[] a, float[] b) { double sum = 0; for (int i = 0; i < a.Length; i++) sum += (double)a[i] * b[i]; return sum; }

    public static float[] Unit(float[] v)
    {
        double size = Math.Sqrt(v.Sum(x => (double)x * x)) + 1e-12;
        return [.. v.Select(x => (float)(x / size))];
    }

    public void Dispose()
    {
        if (_extractor != 0) Destroy(_extractor);
        _extractor = 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Config { public nint Model; public int Threads, Debug; public nint Provider; }

    [LibraryImport(Library, EntryPoint = "SherpaOnnxCreateSpeakerEmbeddingExtractor")] private static partial nint Create(Config* config);
    [LibraryImport(Library, EntryPoint = "SherpaOnnxDestroySpeakerEmbeddingExtractor")] private static partial void Destroy(nint extractor);
    [LibraryImport(Library, EntryPoint = "SherpaOnnxSpeakerEmbeddingExtractorDim")] private static partial int Dim(nint extractor);
    [LibraryImport(Library, EntryPoint = "SherpaOnnxSpeakerEmbeddingExtractorCreateStream")] private static partial nint CreateStream(nint extractor);
    [LibraryImport(Library, EntryPoint = "SherpaOnnxSpeakerEmbeddingExtractorIsReady")] private static partial int IsReady(nint extractor, nint stream);
    [LibraryImport(Library, EntryPoint = "SherpaOnnxSpeakerEmbeddingExtractorComputeEmbedding")] private static partial float* Compute(nint extractor, nint stream);
    [LibraryImport(Library, EntryPoint = "SherpaOnnxSpeakerEmbeddingExtractorDestroyEmbedding")] private static partial void DestroyResult(float* result);
    [LibraryImport(Library, EntryPoint = "SherpaOnnxOnlineStreamAcceptWaveform")] private static partial void Accept(nint stream, int rate, float* samples, int count);
    [LibraryImport(Library, EntryPoint = "SherpaOnnxOnlineStreamInputFinished")] private static partial void Finished(nint stream);
    [LibraryImport(Library, EntryPoint = "SherpaOnnxDestroyOnlineStream")] private static partial void DestroyStream(nint stream);
}
