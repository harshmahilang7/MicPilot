using MultiMic.Core;

namespace MultiMic.Core.Tests;

public class VoiceStageTests
{
    /// <summary>Lets everything through, or nothing.</summary>
    private sealed class Fake(float gain) : IVoiceFilter
    {
        public bool Failed { get; set; }
        public bool Disposed { get; private set; }
        public void Process(Span<float> frame) { foreach (ref float s in frame) s *= gain; }
        public void Dispose() => Disposed = true;
    }

    private readonly List<Fake> _made = [];
    private VoiceStage Stage(float gain) => new(_ => { var f = new Fake(gain); _made.Add(f); return f; });

    private static float Run(VoiceStage stage, int frames, bool voice = true)
    {
        float last = 0;
        for (int i = 0; i < frames; i++)
        {
            float[] f = [.. Enumerable.Repeat(0.2f, AudioFormat.FrameSamples)];
            stage.Process(f, voice);
            last = f[^1];
        }
        return last;
    }

    [Fact]
    public void Off_loads_nothing_and_changes_nothing()
    {
        VoiceStage stage = Stage(0);
        stage.SetVoice([1]);
        Assert.Equal(0.2f, Run(stage, 5));
        Assert.Empty(_made);
    }

    [Fact]
    public void On_filters_and_off_unloads()
    {
        VoiceStage stage = Stage(0);
        stage.SetVoice([1]);
        stage.On = true;
        Assert.Equal(0, Run(stage, 3), 0.001f);
        stage.On = false;
        Assert.Equal(0.2f, Run(stage, 3), 0.001f);
        Assert.False(stage.Loaded);
        Assert.True(_made.Single().Disposed);
    }

    [Fact]
    public void Failed_filter_does_not_silence_the_mic()
    {
        VoiceStage stage = Stage(0);
        stage.SetVoice([1]);
        stage.On = true;
        Run(stage, 3);
        _made[0].Failed = true;
        Assert.Equal(0.2f, Run(stage, 3), 0.001f);
        Assert.True(stage.Failed);
    }

    [Theory]
    [InlineData(0f, true)]
    [InlineData(0.9f, false)]
    public void Knows_when_someone_else_speaks(float gain, bool other)
    {
        VoiceStage stage = Stage(gain);
        stage.SetVoice([1]);
        stage.On = true;
        Run(stage, 100);
        Assert.Equal(other, stage.OtherVoice);
        Run(stage, 1, voice: false);
        Assert.False(stage.OtherVoice);
    }

    [Theory]
    [InlineData(0.9f, VoiceStep.Done)]
    [InlineData(0.1f, VoiceStep.Failed)]
    public void Registers_only_when_the_voice_gets_through_the_check(float gain, VoiceStep expected)
    {
        VoiceStage stage = Stage(gain);
        float[]? saved = null;
        stage.Registered += v => saved = v;
        stage.Register();
        Run(stage, 999);
        Assert.Equal(VoiceStep.Recording, stage.Step);
        Assert.Equal(0.2f, Run(stage, 400)); // others keep hearing the user while registering
        Assert.Equal(VoiceStep.Checking, stage.Step);
        Run(stage, 200);
        Assert.Equal(expected, stage.Step);
        Assert.Equal(expected == VoiceStep.Done, saved is not null);
        Assert.Equal(expected == VoiceStep.Done, stage.HasVoice);
        Assert.False(stage.Loaded);
    }

    [Fact]
    public void Failed_registration_keeps_the_earlier_voice()
    {
        VoiceStage stage = Stage(0);
        stage.SetVoice([1]);
        stage.Register();
        Run(stage, 1600);
        Assert.Equal(VoiceStep.Failed, stage.Step);
        Assert.True(stage.HasVoice);
    }

    [Fact]
    public void Collecting_alone_loads_the_filter_only_while_someone_talks_and_never_changes_the_sound()
    {
        var stage = new VoiceStage(_ => { var f = new Fake(1); _made.Add(f); return f; }, new VoiceSampler { EveryMs = 2000 });
        int clips = 0;
        stage.Sampled += _ => clips++;
        stage.SetVoice([1]);
        stage.Collecting = true;
        Run(stage, 100, voice: false);
        Assert.Empty(_made);
        Assert.Equal(0.2f, Run(stage, 500));
        Assert.True(stage.Loaded);
        Run(stage, 70, voice: false);
        Assert.Equal(1, clips);
        Assert.False(stage.Loaded); // resting until the next clip is due
        Run(stage, 100);
        Assert.False(stage.Loaded);
        Run(stage, 700);
        Assert.True(stage.Loaded);
    }

    [Fact]
    public void Silence_is_not_recorded()
    {
        VoiceStage stage = Stage(1);
        stage.Register();
        Run(stage, 3000, voice: false);
        Assert.Equal(0, stage.Progress);
    }

    [Fact]
    public void Another_persons_voice_does_not_change_the_mic()
    {
        var selector = new SourceSelector { Hold = true };
        MicState[] States(bool second) => [new("a", 0, true, false, 0), new("b", 1, true, second, 40)];
        selector.Hold = false;
        selector.Update([new("a", 0, true, true, 30), new("b", 1, true, false, 0)], 10);
        Assert.Equal("a", selector.ActiveId);
        selector.Hold = true;
        for (int i = 0; i < 200; i++) selector.Update(States(true), 10);
        Assert.Equal("a", selector.ActiveId);
        selector.Hold = false;
        for (int i = 0; i < 100; i++) selector.Update(States(true), 10);
        Assert.Equal("b", selector.ActiveId);
        selector.Hold = true;
        selector.Update([new("b", 1, false, false, 0), new("a", 0, true, false, 0)], 10); // unplugged: must still move on
        Assert.Equal("a", selector.ActiveId);
    }
}

public class SpeakerGuardTests
{
    [Fact]
    public void Closes_for_another_person_and_opens_when_the_user_is_recognised()
    {
        var guard = new SpeakerGuard();
        Assert.True(guard.Open);
        guard.Answer(0.2, 1);
        Assert.True(guard.Open); // one doubt can be a mistake
        guard.Answer(0.2, 1);
        Assert.False(guard.Open);
        guard.Answer(0.39, 1); // unsure
        Assert.False(guard.Open);
        guard.Answer(0.6, 1);
        Assert.True(guard.Open);
        guard.Answer(0.39, 1);
        Assert.True(guard.Open);
    }

    [Fact]
    public void One_misjudged_moment_does_not_cut_the_following_sentences()
    {
        var guard = new SpeakerGuard();
        guard.Answer(0.1, 0.25);
        Assert.True(guard.Open);
        guard.Answer(0.1, 0.5);
        guard.Answer(0.2, 0.8);
        guard.Answer(0.6, 1);
        guard.Paused(3);
        Assert.True(guard.Open);
    }

    [Fact]
    public void Is_more_lenient_with_very_short_speech()
    {
        var guard = new SpeakerGuard();
        guard.Answer(0.2, 0.25);
        Assert.True(guard.Open);
        guard.Answer(0.1, 0.5); // plainly someone else
        Assert.False(guard.Open);
    }

    [Fact]
    public void Long_pauses_close_it_only_while_someone_else_was_recognised_recently()
    {
        var guard = new SpeakerGuard();
        guard.Answer(0.6, 1);
        guard.Paused(1.5);
        Assert.True(guard.Open);
        for (int i = 0; i < 5; i++) guard.Answer(0.1, 1);
        guard.Paused(0.3);
        Assert.False(guard.Open); // still that person, as far as is known
        guard.Answer(0.6, 1);
        guard.Paused(0.3);
        Assert.True(guard.Open); // the user, between two sentences
        guard.Paused(1.5);
        Assert.False(guard.Open);
        guard.Elapse(61);
        guard.Paused(0.3);
        Assert.True(guard.Open);
    }
}
