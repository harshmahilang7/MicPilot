using MultiMic.Core;

namespace MultiMic.Core.Tests;

public class PipelineTests
{
    private sealed class FakeMic(string id, float amplitude, float hz = 200) : IMicSource
    {
        private int _t;
        public string Id => id;
        public bool Usable { get; set; } = true;
        public FrameStats Stats { get; set; }
        public MicBuffer Buffer { get; } = new();
        public void Talk() => Stats = new FrameStats(20 * MathF.Log10(amplitude / MathF.Sqrt(2)), -90, true, false);
        public void Hush() => Stats = new FrameStats(-70, -70, false, false);
        public void Feed()
        {
            var f = new float[AudioFormat.FrameSamples];
            for (int i = 0; i < f.Length; i++) f[i] = amplitude * MathF.Sin(2 * MathF.PI * hz * _t++ / 48000f);
            Buffer.Write(f);
        }
    }

    private readonly VoicePipeline _pipeline = new();
    private readonly FakeMic _headset = new("headset", 0.3f), _table = new("table", 0.3f);

    private float[] Run(int frames)
    {
        var all = new List<float>();
        var frame = new float[AudioFormat.FrameSamples];
        for (int i = 0; i < frames; i++)
        {
            _headset.Feed(); _table.Feed();
            _pipeline.ProduceFrame([_headset, _table], frame);
            all.AddRange(frame);
        }
        return [.. all];
    }

    private static float Peak(IEnumerable<float> s) => s.Max(Math.Abs);
    private static float BiggestStep(float[] s) => Enumerable.Range(1, s.Length - 1).Max(i => Math.Abs(s[i] - s[i - 1]));

    [Fact]
    public void A_headset_taken_off_loses_to_the_table_mic_although_it_is_silent_between_words()
    {
        var headset = new FakeMic("headset", 0.05f);
        var table = new FakeMic("table", 0.05f);
        var pipeline = new VoicePipeline();
        pipeline.Selector.WornId = "headset";
        var frame = new float[AudioFormat.FrameSamples];
        void Speak(int frames, float headsetDb, float tableDb)
        {
            for (int i = 0; i < frames; i++)
            {
                headset.Stats = new FrameStats(headsetDb, -95, headsetDb > -80, false);
                table.Stats = new FrameStats(tableDb, -60, tableDb > -55, false);
                headset.Feed(); table.Feed();
                pipeline.ProduceFrame([headset, table], frame);
            }
        }
        Speak(300, -30, -45);
        Assert.Equal("headset", pipeline.Selector.ActiveId); // worn
        Speak(100, -95, -60);
        Speak(60, -58, -32); // taken off, the user leans over the table mic
        Assert.Equal("table", pipeline.Selector.ActiveId);
        Speak(2000, -58, -32);
        Speak(400, -95, -60); // a pause: back to the worn one
        Speak(60, -58, -32);
        Assert.Equal("table", pipeline.Selector.ActiveId); // still known to be faint
    }

    [Fact]
    public void Switching_mics_has_no_click_and_never_doubles_the_voice()
    {
        _pipeline.EvenLevel = false; // the levels below are the raw ones
        _table.Talk(); _headset.Hush();
        Run(100);
        _table.Hush(); _headset.Talk();
        float[] during = Run(100);
        Assert.Equal("headset", _pipeline.Selector.ActiveId);
        Assert.True(BiggestStep(during) < 0.02f);
        Assert.True(Peak(during[^4800..]) < 0.31f); // one mic only, once the fade is over
        Assert.True(Peak(during) < 0.3f * 1.42f);   // equal-power bound while fading
    }

    [Fact]
    public void Quiet_headset_and_loud_table_mic_sound_equally_loud_after_a_switch()
    {
        var headset = new FakeMic("headset", 0.01f); // -43 dB, as measured on a real 3.5 mm headset
        var table = new FakeMic("table", 0.08f);     // -25 dB
        var frame = new float[AudioFormat.FrameSamples];
        float Loudest(int frames)
        {
            float peak = 0;
            for (int i = 0; i < frames; i++) { headset.Feed(); table.Feed(); _pipeline.ProduceFrame([headset, table], frame); peak = Peak(frame); }
            return peak;
        }
        table.Talk(); headset.Hush();
        float onTable = Loudest(200);
        table.Hush(); headset.Talk();
        float onHeadset = Loudest(200);
        Assert.Equal("headset", _pipeline.Selector.ActiveId);
        Assert.InRange(20 * MathF.Log10(onHeadset / onTable), -2, 2);
    }

    [Fact]
    public void Mute_gives_pure_silence_without_a_click_and_keeps_frames_coming()
    {
        _pipeline.EvenLevel = false;
        _table.Talk();
        Run(50);
        _pipeline.Mute.ToggleMute();
        float[] s = Run(50);
        Assert.Equal(50 * AudioFormat.FrameSamples, s.Length);
        Assert.True(BiggestStep(s) < 0.02f);
        Assert.Equal(0, Peak(s[960..]));
        _pipeline.Mute.ToggleMute();
        Assert.True(Peak(Run(50)) > 0.25f);
    }

    [Fact]
    public void Volume_scales_the_output()
    {
        _pipeline.EvenLevel = false;
        _table.Talk();
        _pipeline.Volume = 0.5f;
        Run(50);
        Assert.InRange(Peak(Run(20)), 0.14f, 0.16f);
    }

    [Fact]
    public void Speaking_while_muted_is_reported_only_when_muted()
    {
        _table.Talk();
        Run(200);
        Assert.False(_pipeline.SpeakingWhileMuted);
        _pipeline.Mute.Muted = true;
        Run(30);
        Assert.False(_pipeline.SpeakingWhileMuted);
        Run(60);
        Assert.True(_pipeline.SpeakingWhileMuted);
    }

    [Fact]
    public void No_mics_at_all_still_gives_silent_frames()
    {
        var frame = new float[AudioFormat.FrameSamples];
        frame[0] = 1;
        _pipeline.ProduceFrame([], frame);
        Assert.Equal(0, Peak(frame));
    }

    [Fact]
    public void Buffer_survives_starvation_and_overload_without_clicks()
    {
        var mic = new FakeMic("m", 0.3f);
        var frame = new float[AudioFormat.FrameSamples];
        var all = new List<float>();
        for (int i = 0; i < 400; i++)
        {
            int feeds = i % 50 == 20 ? 0 : i % 50 == 40 ? 6 : 1;
            for (int k = 0; k < feeds; k++) mic.Feed();
            mic.Buffer.Read(frame);
            all.AddRange(frame);
            Assert.True(mic.Buffer.Count <= AudioFormat.FrameSamples * 6);
        }
        Assert.True(BiggestStep([.. all]) < 0.03f);
    }
}

public class NoLostSpeechTests
{
    private static float[] Ramp(int from) => [.. Enumerable.Range(from, AudioFormat.FrameSamples).Select(i => i * 1e-5f)];

    [Fact]
    public void Rewinding_repeats_exactly_what_was_missed_and_catches_up_in_silence()
    {
        var buffer = new MicBuffer();
        var f = new float[AudioFormat.FrameSamples];
        int n = 0;
        for (int i = 0; i < 40; i++) { buffer.Write(Ramp(n)); n += f.Length; buffer.Read(f); }
        float last = f[^1];
        buffer.Rewind(200);
        buffer.Write(Ramp(n)); n += f.Length;
        buffer.Read(f);
        Assert.Equal(last - (9600 - 1) * 1e-5f, f[0], 3e-5f);
        float before = f[^1];
        buffer.Write(Ramp(n)); buffer.Read(f);
        Assert.Equal(before + 1e-5f, f[0], 3e-5f); // continuous
        Assert.True(buffer.Count > 9000);
        for (int i = 0; i < 40; i++) { buffer.Write(new float[AudioFormat.FrameSamples]); buffer.Read(f); }
        Assert.True(buffer.Count <= AudioFormat.FrameSamples * 3);
    }

    private sealed class Dropping : INoiseSuppressor
    {
        private float[] _late = new float[AudioFormat.FrameSamples];
        private int _n;
        public void Process(Span<float> frame) { float[] now = frame.ToArray(); if (_n++ % 10 == 9) frame.Clear(); else _late.CopyTo(frame); _late = now; }
        public void Dispose() { }
    }

    [Fact]
    public void Holes_the_suppressor_leaves_in_speech_are_filled()
    {
        var stage = new NoiseStage(() => new Dropping()) { Level = NoiseLevel.High };
        for (int i = 0; i < 100; i++) stage.Process([.. Enumerable.Repeat(0.0001f, AudioFormat.FrameSamples)]);
        float least = 1;
        for (int i = 0; i < 100; i++) { float[] f = [.. Enumerable.Repeat(0.2f, AudioFormat.FrameSamples)]; stage.Process(f); if (i > 5) least = Math.Min(least, f[^1]); }
        Assert.True(least > 0.15f);
    }
}
