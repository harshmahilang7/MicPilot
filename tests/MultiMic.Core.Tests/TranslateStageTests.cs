using MultiMic.Core;

namespace MultiMic.Core.Tests;

public class TranslateStageTests
{
    private sealed class Fake : ITranslator
    {
        public bool Ready { get; set; } = true;
        public bool Failed { get; set; }
        public bool English { get; set; }
        public bool Unfinished { get; set; }
        public (string, string) Last => ("a", "b");
        public bool Throws { get; set; }
        public bool Disposed { get; private set; }
        public List<int> Sentences { get; } = [];
        public Task<bool> IsEnglishAsync(float[] start, CancellationToken stop) => Task.FromResult(English);
        public Task<bool> TranslateAsync(float[] sentence, Action<float[]> play, Action unfinished, CancellationToken stop)
        {
            if (Unfinished) unfinished();
            lock (Sentences) Sentences.Add(sentence.Length / AudioFormat.FrameSamples);
            if (Throws) throw new InvalidOperationException();
            if (English) return Task.FromResult(false);
            play([.. Enumerable.Repeat(0.5f, 48000)]);
            return Task.FromResult(true);
        }
        public void Dispose() => Disposed = true;
    }

    private readonly Fake _fake = new();
    private readonly TranslateStage _stage;
    public TranslateStageTests() => _stage = new TranslateStage(() => _fake) { On = true };

    /// <summary>The user's voice is 0.1; the translation is 0.5. Returns what went out, frame by frame.</summary>
    private float[] Run(int frames, bool voice, bool muted = false, bool released = false)
    {
        var heard = new float[frames];
        for (int i = 0; i < frames; i++)
        {
            float[] f = [.. Enumerable.Repeat(voice ? 0.1f : 0f, AudioFormat.FrameSamples)];
            _stage.Process(f, voice, muted, released && i == 0);
            heard[i] = MathF.Round(f[0], 1); // the room tone and the fade are far smaller
            if (i % 10 == 0) Thread.Sleep(1); // lets the worker run
        }
        return heard;
    }

    [Fact]
    public void Hindi_is_replaced_and_only_after_the_sentence()
    {
        Assert.All(Run(200, true), x => Assert.Equal(0, x));
        Thread.Sleep(30);
        Assert.All(Run(33, false), x => Assert.Equal(0, x)); // prepared, but it might go on
        Thread.Sleep(30);
        float[] after = Run(150, false);
        Assert.Contains(0.5f, after);
        Assert.True(after.Count(x => x == 0.1f) <= 2); // only the fade at the end passes this level
    }

    [Fact]
    public void A_short_pause_does_not_split_the_sentence()
    {
        Run(100, true); Run(30, false); Thread.Sleep(30);
        Run(100, true);
        float[] end = Run(60, false);
        Thread.Sleep(30);
        Assert.InRange(end.Concat(Run(200, false)).Count(x => x == 0.5f), 93, 100); // one second // one answer of 1 s, not two
        lock (_fake.Sentences) Assert.True(_fake.Sentences[^1] >= 230); // the whole sentence
    }

    [Fact]
    public void Someone_looking_for_words_is_given_time()
    {
        _fake.Unfinished = true;
        Run(100, true); Run(10, false); Thread.Sleep(30);
        Assert.DoesNotContain(0.5f, Run(60, false));
        _fake.Unfinished = false;
        Run(100, true); Run(10, false); Thread.Sleep(30);
        Assert.Contains(0.5f, Run(60, false));
        lock (_fake.Sentences) Assert.True(_fake.Sentences[^1] >= 260); // both parts as one sentence
    }

    [Fact]
    public void English_goes_out_in_the_original_voice()
    {
        _fake.English = true;
        float[] all = [.. Run(300, true), .. Run(250, false)];
        Assert.DoesNotContain(0.5f, all);
        Assert.InRange(all.Count(x => x == 0.1f), 295, 305);
    }

    [Fact]
    public void Released_talk_key_ends_the_sentence_at_once()
    {
        Run(100, true); Run(1, false, released: true); Thread.Sleep(30);
        Assert.Contains(0.5f, Run(5, false));
    }

    [Fact]
    public void With_the_talk_key_up_the_first_silence_is_the_end()
    {
        _fake.Unfinished = true; // even then: the user has let go
        Run(100, true);
        var heard = new List<float>();
        for (int i = 0; i < 12; i++) { var f = new float[AudioFormat.FrameSamples]; _stage.Process(f, false, false, keyUp: true); heard.Add(MathF.Round(f[0], 1)); Thread.Sleep(5); }
        Assert.Contains(0.5f, heard); // toggle mode waits 36 frames
    }

    [Fact]
    public void Mute_drops_what_was_about_to_be_said()
    {
        Run(100, true); Run(60, false, muted: true); Thread.Sleep(30);
        Assert.All(Run(150, false), x => Assert.Equal(0, x));
    }

    [Fact]
    public void Original_voice_is_used_while_loading_when_failed_and_after_an_error()
    {
        _fake.Ready = false;
        Assert.All(Run(20, true), x => Assert.Equal(0.1f, x));
        (_fake.Ready, _fake.Failed) = (true, true);
        Assert.All(Run(20, true), x => Assert.Equal(0.1f, x));
        (_fake.Failed, _fake.Throws) = (false, true);
        Run(100, true); Run(45, false); Thread.Sleep(30);
        Assert.Contains(0.1f, Run(150, false));
    }

    [Fact]
    public void Off_unloads_everything()
    {
        Run(10, true);
        Assert.True(_stage.Loaded);
        _stage.On = false;
        Assert.All(Run(5, true), x => Assert.Equal(0.1f, x));
        Assert.False(_stage.Loaded);
        Assert.True(_fake.Disposed);
    }

    [Fact]
    public void Steady_noise_taken_for_speech_does_not_delay_the_answer()
    {
        Run(200, true);
        for (int i = 0; i < 50; i++) { _stage.Process([.. Enumerable.Repeat(0.003f, AudioFormat.FrameSamples)], true, false); if (i % 10 == 0) Thread.Sleep(1); }
        Thread.Sleep(30);
        Assert.Contains(0.5f, Run(5, false));
    }

    [Fact]
    public void There_is_never_dead_silence_between_sentences()
    {
        Run(100, true);
        for (int i = 0; i < 200; i++)
        {
            var f = new float[AudioFormat.FrameSamples];
            _stage.Process(f, false, false);
            double db = 10 * Math.Log10(f.Sum(x => (double)x * x) / f.Length + 1e-12);
            Assert.True(db > -80);
            if (i % 10 == 0) Thread.Sleep(1);
        }
    }
}
