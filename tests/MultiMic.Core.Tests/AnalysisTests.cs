using MultiMic.Core;

namespace MultiMic.Core.Tests;

public class AnalysisTests
{
    private sealed class AlwaysSpeech : IVoiceDetector
    {
        public bool IsSpeech(ReadOnlySpan<float> frame) => true;
        public void Dispose() { }
    }

    private static readonly Random Rng = new(1);

    private static float[] Noise(float amplitude) =>
        [.. Enumerable.Range(0, AudioFormat.FrameSamples).Select(_ => (float)(Rng.NextDouble() * 2 - 1) * amplitude)];

    private static float[] Tone(float amplitude) =>
        [.. Enumerable.Range(0, AudioFormat.FrameSamples).Select(i => amplitude * MathF.Sin(2 * MathF.PI * 200 * i / 48000f))];

    [Fact]
    public void Steady_fan_noise_is_not_voice_even_if_the_detector_is_fooled()
    {
        var analyzer = new MicAnalyzer(new AlwaysSpeech());
        FrameStats s = default;
        for (int i = 0; i < 1500; i++) s = analyzer.Process(Noise(0.02f));
        Assert.False(s.IsVoice);
    }

    [Fact]
    public void Signal_well_above_the_noise_floor_is_voice()
    {
        var analyzer = new MicAnalyzer(new AlwaysSpeech());
        for (int i = 0; i < 300; i++) analyzer.Process(Noise(0.002f));
        Assert.True(analyzer.Process(Tone(0.2f)).IsVoice);
    }

    [Fact]
    public void Hiss_after_hardware_unmute_is_not_voice()
    {
        var analyzer = new MicAnalyzer(new AlwaysSpeech());
        for (int i = 0; i < 300; i++) analyzer.Process(new float[AudioFormat.FrameSamples]);
        Assert.False(analyzer.Process(Noise(0.0005f)).IsVoice);
    }

    [Theory]
    [InlineData(1f)]
    [InlineData(0.01f)]
    public void Signal_to_noise_does_not_depend_on_how_quiet_the_mic_is(float gain)
    {
        var analyzer = new MicAnalyzer(new AlwaysSpeech());
        for (int i = 0; i < 300; i++) analyzer.Process(Noise(0.005f * gain));
        Assert.Equal(30, analyzer.Process(Tone(0.13f * gain)).SnrDb, 2f);
    }

    [Fact]
    public void Silence_and_loud_clean_speech_are_not_faults()
    {
        var faults = new FaultDetector();
        for (int i = 0; i < 500; i++) Assert.False(faults.Process(new float[AudioFormat.FrameSamples]));
        for (int i = 0; i < 500; i++) Assert.False(faults.Process(Tone(0.9f)));
    }

    [Fact]
    public void Sustained_clipping_is_a_fault_and_recovers()
    {
        var faults = new FaultDetector();
        float[] clipped = [.. Tone(3f).Select(x => Math.Clamp(x, -1f, 1f))];
        bool faulty = false;
        for (int i = 0; i < 50; i++) faulty = faults.Process(clipped);
        Assert.True(faulty);
        for (int i = 0; i < 400; i++) faulty = faults.Process(Tone(0.3f));
        Assert.False(faulty);
    }

    [Fact]
    public void Repeated_crackle_is_a_fault_but_one_pop_is_not()
    {
        float[] pop = Tone(0.1f);
        pop[100] = 0.9f;
        var faults = new FaultDetector();
        Assert.False(faults.Process(pop));
        bool faulty = false;
        for (int i = 0; i < 90; i++) faulty = faults.Process(i % 3 == 0 ? pop : Tone(0.1f));
        Assert.True(faulty);
    }

    [Theory]
    [InlineData("Microphone (2- KREO KAST)", "Microphone (KREO KAST)")]
    [InlineData("Microphone (KREO KAST)", "Microphone (KREO KAST)")]
    public void Stable_name_ignores_the_usb_port_prefix(string name, string expected) =>
        Assert.Equal(expected, MicPolicy.StableName(name));

    [Theory]
    [InlineData("CABLE Output (VB-Audio Virtual Cable)", true)]
    [InlineData("Stereo Mix (Realtek USB Audio)", true)]
    [InlineData("Microphone (Realtek USB Audio)", false)]
    public void Virtual_inputs_are_recognised(string name, bool expected) =>
        Assert.Equal(expected, MicPolicy.IsVirtual(name));
}
