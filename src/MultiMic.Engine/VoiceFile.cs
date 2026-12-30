using MultiMic.Core;
using NAudio.Wave;

namespace MultiMic.Engine;

/// <summary>
/// Registers a voice from a recording instead of the mic. The same steps and the same check as
/// live, on a stage of its own, so the microphone in use is not disturbed.
/// </summary>
public sealed class VoiceFile : IDisposable
{
    public const double LeastSpeechSeconds = 6;
    private const int LongestSeconds = 300;

    private readonly VoiceStage _stage = new(voice => new VoiceProcess(voice));
    private volatile bool _stop;
    private volatile string? _problem;

    /// <param name="done">Gets the voice once it has passed the check.</param>
    public VoiceFile(string path, Action<float[]> done)
    {
        _stage.Registered += done;
        new Thread(() =>
        {
            try { Run(path); }
            catch (Exception ex)
            {
                Log.Write($"Recording not usable: {ex.Message}");
                _problem = "This file cannot be read. Try mp3, m4a, wav or a WhatsApp voice message.";
            }
        }) { IsBackground = true, Name = "Voice from file" }.Start();
    }

    public VoiceStep Step => _problem is not null ? VoiceStep.Failed : _stage.Step == VoiceStep.None ? VoiceStep.Recording : _stage.Step;
    public int Progress => _stage.Progress;
    public string? Problem => _problem;

    private void Run(string path)
    {
        float[] sound = Read(path);
        const int n = AudioFormat.FrameSamples;
        int frames = sound.Length / n;
        var voice = new bool[frames];
        using (var detector = new WebRtcVoiceDetector())
        {
            var analyzer = new MicAnalyzer(detector);
            for (int f = 0; f < frames; f++) voice[f] = analyzer.Process(sound.AsSpan(f * n, n)).IsVoice;
        }
        double speech = voice.Count(v => v) * AudioFormat.FrameMs / 1000;
        Log.Write($"Recording: {frames / 100.0:F1} s, {speech:F1} s of speech");
        if (speech < LeastSpeechSeconds)
        {
            _problem = $"Only {speech:F0} seconds of clear speech were found. At least {LeastSpeechSeconds} are needed, 15 are better.";
            return;
        }

        _stage.Register(Math.Min(10, speech));
        using var clock = new AudioClock();
        var frame = new float[n];
        for (int f = 0; !_stop && _stage.Step is VoiceStep.Recording or VoiceStep.Checking; f = (f + 1) % frames)
        {
            if (_stage.Step == VoiceStep.Checking) clock.WaitNext(); // recognition works at real speed
            sound.AsSpan(f * n, n).CopyTo(frame);
            _stage.Process(frame, voice[f]);
        }
        if (_stage.Step == VoiceStep.Failed) _problem = "The voice in this recording was not clear enough. Use one with only you speaking, without music.";
    }

    /// <summary>48 kHz mono, at a common level. Windows does the decoding.</summary>
    private static float[] Read(string path)
    {
        var start = new byte[200];
        using (var file = File.OpenRead(path)) file.ReadAtLeast(start, start.Length, throwOnEndOfStream: false);
        using WaveStream reader = OggOpus.Is(start) ? new StreamMediaFoundationReader(new MemoryStream(OggOpus.ToWebM(File.ReadAllBytes(path)))) : new MediaFoundationReader(path);
        ISampleProvider source = reader.ToSampleProvider();
        int channels = source.WaveFormat.Channels, rate = source.WaveFormat.SampleRate;
        var mono = new List<float>();
        var buffer = new float[rate * channels];
        for (int read; (read = source.Read(buffer, 0, buffer.Length)) > 0 && mono.Count < rate * LongestSeconds;)
            for (int i = 0; i + channels <= read; i += channels) mono.Add(buffer.AsSpan(i, channels).ToArray().Average());

        double step = rate / (double)AudioFormat.SampleRate;
        var result = new float[(int)(mono.Count / step)];
        for (int i = 0; i < result.Length; i++)
        {
            double at = i * step;
            int k = (int)at;
            float next = k + 1 < mono.Count ? mono[k + 1] : mono[k];
            result[i] = mono[k] + (next - mono[k]) * (float)(at - k);
        }
        float peak = result.Length == 0 ? 0 : result.Max(Math.Abs);
        if (peak > 1e-4f) for (int i = 0; i < result.Length; i++) result[i] *= 0.5f / peak;
        return result;
    }

    public void Dispose()
    {
        _stop = true;
        _stage.Stop();
    }
}
