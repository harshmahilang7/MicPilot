using System.Runtime.InteropServices;

namespace MultiMic.Voice;

/// <summary>
/// VoxLock: keeps the registered person's voice and removes everyone else's, also while both
/// speak. Live, 16 kHz mono, on this PC only.
/// </summary>
public sealed unsafe partial class VoiceIsolator : IDisposable
{
    public const int SampleRate = 16000;
    private const string Library = "sherpa-onnx-c-api";
    private nint _handle;

    /// <param name="folder">Holds enroll.onnx and chunk_int8.onnx.</param>
    /// <param name="voice">At least 3 seconds of the person to keep.</param>
    public VoiceIsolator(string folder, ReadOnlySpan<float> voice, int threads)
    {
        nint[] text = [.. new[] { "", "cpu", Path.Combine(folder, "enroll.onnx"), Path.Combine(folder, "chunk_int8.onnx") }.Select(Marshal.StringToCoTaskMemUTF8)];
        try
        {
            var config = new Config { Gtcrn = text[0], Threads = threads, Provider = text[1], DpdfNet = text[0], Enroll = text[2], Chunk = text[3], Sample = text[0] };
            _handle = Create(&config);
        }
        finally { foreach (nint t in text) Marshal.FreeCoTaskMem(t); }
        if (_handle == 0) throw new InvalidOperationException("The voice isolation model could not be loaded");
        int result;
        fixed (float* p = voice) result = SetVoiceSample(_handle, p, voice.Length, SampleRate);
        if (result != 0) { Dispose(); throw new InvalidOperationException("The voice sample was not accepted"); }
    }

    /// <summary>Returns the isolated sound that is ready; often a different length than what went in.</summary>
    public float[] Process(ReadOnlySpan<float> samples)
    {
        Audio* audio;
        fixed (float* p = samples) audio = Run(_handle, p, samples.Length, SampleRate);
        if (audio == null) return [];
        try { return new ReadOnlySpan<float>(audio->Samples, audio->Count).ToArray(); }
        finally { DestroyAudio(audio); }
    }

    public void Dispose()
    {
        if (_handle != 0) Destroy(_handle);
        _handle = 0;
    }

    // Mirrors SherpaOnnxOnlineSpeechDenoiserConfig of sherpa-onnx 2.0.4.
    [StructLayout(LayoutKind.Sequential)]
    private struct Config
    {
        public nint Gtcrn;
        public int Threads, Debug;
        public nint Provider;
        public nint DpdfNet; public float DpdfNetLimit;
        public nint Enroll, Chunk, Sample;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Audio { public float* Samples; public int Count, SampleRate; }

    [LibraryImport(Library, EntryPoint = "SherpaOnnxCreateOnlineSpeechDenoiser")] private static partial nint Create(Config* config);
    [LibraryImport(Library, EntryPoint = "SherpaOnnxDestroyOnlineSpeechDenoiser")] private static partial void Destroy(nint handle);
    [LibraryImport(Library, EntryPoint = "SherpaOnnxOnlineSpeechDenoiserSetVoiceSample")] private static partial int SetVoiceSample(nint handle, float* samples, int count, int rate);
    [LibraryImport(Library, EntryPoint = "SherpaOnnxOnlineSpeechDenoiserRun")] private static partial Audio* Run(nint handle, float* samples, int count, int rate);
    [LibraryImport(Library, EntryPoint = "SherpaOnnxDestroyDenoisedAudio")] private static partial void DestroyAudio(Audio* audio);
}
