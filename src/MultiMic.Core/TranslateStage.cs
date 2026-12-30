using System.Threading.Channels;

namespace MultiMic.Core;

/// <summary>Turns finished speech into English speech. All sound is 48 kHz mono.</summary>
public interface ITranslator : IDisposable
{
    bool Ready { get; }
    /// <summary>It cannot work, so the original voice must be used.</summary>
    bool Failed { get; }
    /// <summary>What was understood and said for the sentence before; empty when it is not known.</summary>
    (string Heard, string English) Last { get; }
    /// <summary>Whether the beginning of a sentence is English.</summary>
    Task<bool> IsEnglishAsync(float[] start, CancellationToken stop);
    /// <summary>Hands over English speech piece by piece, or returns false when the sentence already was English.</summary>
    /// <param name="unfinished">Called when the speaker seems to be looking for words, so that more time is given.</param>
    Task<bool> TranslateAsync(float[] sentence, Action<float[]> play, Action unfinished, CancellationToken stop);
}

/// <summary>
/// Listens for sentences and replaces them with English in the user's voice. Speech that already
/// is English passes in the original voice, delayed only by the time it takes to notice that.
/// A short pause already starts the translation, but it is only spoken when the pause turns out to
/// be the end; if the user goes on, the whole sentence is translated anew.
/// While the translator is loading or broken the original voice passes unchanged.
/// </summary>
public sealed class TranslateStage(Func<ITranslator> create) : IDisposable
{
    private const int Frame = AudioFormat.FrameSamples;
    // In frames of 10 ms.
    private const int Before = 25, TryPause = 4, EndPause = 36, EndPauseShort = 26, UnfinishedPause = 80, Short = 60, CheckAfter = 100, LeastSpeech = 20, Long = 800, LongPause = 25, Longest = 1400;
    private const double Speed = 1, CatchUpSpeed = 1.25; // any change of speed is slightly audible
    private const int FadeOut = 4 * Frame;
    // Total silence between two sentences sounds as if the mic were switched on and off, so a very
    // soft room tone stays under everything, as telephone systems do it.
    private const float LeastTone = 0.0005f, MostTone = 0.0016f; // about -66 and -56 dB
    private readonly Random _random = new(1);
    private float _tone = LeastTone, _toneState;
    private const int StartLevel = 10 * Frame;

    /// <summary>The sound for one sentence. Sentences are played one after the other.</summary>
    private sealed class Segment
    {
        private readonly SpeechQueue _sound = new();
        public int Count => _sound.Count;
        public bool Done { get; set; }
        /// <summary>Prepared, but the sentence may still go on.</summary>
        public bool Held { get; set; }
        public bool Unfinished { get; set; }
        public (string Heard, string English) Said { get; set; }
        public bool Started { get; set; }
        public bool Original { get; set; }
        public long EndedAt { get; set; } = Environment.TickCount64;
        public double Seconds { get; init; }
        public CancellationTokenSource Cancel { get; } = new();

        public void Add(float[] s) => _sound.Add(s);
        public void Read(Span<float> frame, double speed) => _sound.Read(frame, speed);
    }

    private readonly Lock _gate = new();
    private readonly Queue<float[]> _before = new();
    private readonly List<Segment> _segments = [];
    private List<float[]> _sentence = [];
    private ITranslator? _translator;
    private Channel<(float[] Sound, Segment Into)>? _jobs;
    private CancellationTokenSource _stop = new();
    private Segment? _direct, _early;
    private bool _on, _talking, _checked, _playing;
    private float _loud, _floor = 1;
    private int _spoken, _silence, _onset, _id;
    private long _lastVoice;

    /// <summary>Gets the timing of every sentence, never its words.</summary>
    public Action<string>? Report { get; init; }

    /// <summary>What was understood and what was said, after each sentence.</summary>
    public Action<string, string>? Spoken { get; init; }

    public bool On { get { lock (_gate) return _on; } set { lock (_gate) _on = value; } }
    /// <summary>Loads anew, because the translator must be a different one.</summary>
    public void Restart() { lock (_gate) if (_translator is not null) Unload(); }
    public bool Loading { get { lock (_gate) return _on && _translator is null or { Ready: false, Failed: false }; } }
    /// <summary>Translating now, so what goes out is no longer the live voice.</summary>
    public bool Active { get { lock (_gate) return _on && _translator is { Ready: true, Failed: false }; } }
    public bool Failed { get { lock (_gate) return _translator?.Failed == true; } }
    public bool Loaded { get { lock (_gate) return _translator is not null; } }

    /// <param name="released">The talk key was just released: the sentence is over at once.</param>
    /// <param name="keyUp">The talk key is up, so the first silence is the end; no need to wait whether the user goes on.</param>
    public void Process(Span<float> frame, bool voice, bool muted, bool released = false, bool keyUp = false)
    {
        lock (_gate)
        {
            if (!_on)
            {
                if (_translator is not null) Unload();
                return;
            }
            if (_translator is null)
            {
                _translator = create();
                _stop = new CancellationTokenSource();
                _jobs = Channel.CreateUnbounded<(float[], Segment)>();
                _ = WorkAsync(_translator, _jobs.Reader, _stop.Token);
            }
            if (!_translator.Ready || _translator.Failed) return;
            if (muted)
            {
                EndSentence();
                _before.Clear();
                _segments.Clear();
                frame.Clear();
                return;
            }
            // In a noisy room the detector hears speech without end, and the answer would wait for it.
            float power = 0;
            foreach (float s in frame) power += s * s;
            _loud = Math.Max(power, _loud * 0.997f); // falls 1.3 dB per second
            // The background: falls at once, rises slowly, so a noisy room is told from speech.
            _floor = power < _floor ? power : _floor * 1.003f + 1e-9f;
            Listen(frame.ToArray(), voice && power > Math.Max(_loud * 0.015f, Math.Min(_floor * 6, _loud * 0.2f)), released, keyUp);
            Play(frame);
            AddRoomTone(frame);
        }
    }

    private void Listen(float[] frame, bool voice, bool released, bool keyUp)
    {
        if (!_talking)
        {
            _before.Enqueue(frame);
            if (_before.Count > Before) _before.Dequeue();
            _onset = voice ? _onset + 1 : 0;
            if (_onset < 3) return;
            (_talking, _spoken, _silence) = (true, _onset, 0);
            _sentence = [.. _before];
            _before.Clear();
            return;
        }

        _sentence.Add(frame);
        _direct?.Add(frame);
        if (voice)
        {
            _lastVoice = Environment.TickCount64;
            _spoken++;
            _silence = 0;
            if (_early is not null) // the sentence goes on
            {
                _early.Cancel.Cancel();
                _segments.Remove(_early);
                _early = null;
            }
        }
        else _silence++;

        if (!_checked && _spoken >= CheckAfter)
        {
            _checked = true;
            _ = CheckAsync(_translator!, Join(_sentence), _id, _stop.Token);
        }
        if (_silence == TryPause && _direct is null && _spoken >= LeastSpeech) _early = Submit(held: true);
        bool over = _silence >= (_early is { Unfinished: true } ? UnfinishedPause : _spoken < Short ? EndPauseShort : EndPause) || released || keyUp && _silence >= TryPause || _sentence.Count >= Long && _silence >= LongPause && _early is not { Unfinished: true } || _sentence.Count >= Longest;
        if (!over) return;
        if (_early is not null) (_early.Held, _early.EndedAt) = (false, _lastVoice);
        else if (_direct is null && _spoken >= LeastSpeech) Submit(held: false);
        _early = null;
        EndSentence();
    }

    private Segment Submit(bool held)
    {
        var into = new Segment { Held = held, EndedAt = _lastVoice, Seconds = _sentence.Count / 100.0 };
        _segments.Add(into);
        _jobs!.Writer.TryWrite((Join(_sentence), into));
        return into;
    }

    private void EndSentence()
    {
        if (_early is not null) { _early.Cancel.Cancel(); _segments.Remove(_early); _early = null; }
        if (_direct is not null) _direct.Done = true;
        _direct = null;
        (_talking, _checked, _onset) = (false, false, 0);
        _id++;
    }

    private async Task CheckAsync(ITranslator translator, float[] start, int id, CancellationToken stop)
    {
        bool english;
        try { english = await translator.IsEnglishAsync(start, stop); }
        catch (Exception) { return; } // the whole sentence is looked at again anyway
        lock (_gate)
        {
            if (!english || id != _id || !_talking || _direct is not null) return;
            if (_early is not null) { _early.Cancel.Cancel(); _segments.Remove(_early); _early = null; }
            _direct = new Segment { Original = true };
            foreach (float[] f in _sentence) _direct.Add(f);
            _segments.Add(_direct);
        }
    }

    private async Task WorkAsync(ITranslator translator, ChannelReader<(float[] Sound, Segment Into)> jobs, CancellationToken stop)
    {
        try
        {
            await foreach (var (sound, into) in jobs.ReadAllAsync(stop))
            {
                if (into.Cancel.IsCancellationRequested) continue;
                using var either = CancellationTokenSource.CreateLinkedTokenSource(stop, into.Cancel.Token);
                bool translated = false;
                try { translated = await translator.TranslateAsync(sound, s => { lock (_gate) into.Add(s); }, () => { lock (_gate) into.Unfinished = true; }, either.Token); }
                catch (OperationCanceledException) when (!stop.IsCancellationRequested) { if (into.Cancel.IsCancellationRequested) continue; }
                catch (Exception ex) when (ex is not OperationCanceledException || !stop.IsCancellationRequested) { translated = into.Count > 0; }
                lock (_gate)
                {
                    into.Said = translator.Last;
                    if (!translated) { into.Original = true; into.Add(sound); } // English, or it went wrong: better the real voice than nothing
                    into.Done = true;
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    private void AddRoomTone(Span<float> frame)
    {
        _tone += (Math.Clamp(MathF.Sqrt(_floor / Frame), LeastTone, MostTone) - _tone) * 0.002f;
        foreach (ref float s in frame)
        {
            _toneState += ((float)(_random.NextDouble() * 2 - 1) - _toneState) * 0.12f; // dull, like a room, not a hiss
            s += _toneState * _tone * 6;
        }
    }

    private void Play(Span<float> frame)
    {
        frame.Clear();
        while (_segments.Count > 0 && _segments[0] is { Done: true, Count: 0, Held: false }) { if (_segments[0].Said.Heard is { Length: > 0 }) Spoken?.Invoke(_segments[0].Said.Heard, _segments[0].Said.English); _segments.RemoveAt(0); _playing = false; }
        if (_segments.Count == 0) return;
        Segment s = _segments[0];
        if (s.Held) return;
        if (!_playing && s.Count < StartLevel && !s.Done) return;
        if (!s.Started)
        {
            s.Started = true;
            Report?.Invoke($"Translation: {s.Seconds:F1} s of speech, answered {Environment.TickCount64 - s.EndedAt} ms after its last word, {_segments.Count - 1} more waiting");
        }
        _playing = true;
        if (s.Count < frame.Length && !s.Done) { _playing = false; return; } // ran dry: collect again
        // Behind: speak a little faster, so that the delay does not pile up while the user goes on.
        s.Read(frame, s == _direct || s.Original ? 1 : _segments.Count > 1 ? CatchUpSpeed : Speed);
        if (s.Done && s.Count < FadeOut) // fades away instead of stopping dead
        {
            float from = Math.Min(1, (s.Count + frame.Length) / (float)FadeOut), to = s.Count / (float)FadeOut;
            for (int i = 0; i < frame.Length; i++) frame[i] *= from + (to - from) * i / frame.Length;
        }
    }

    private void Unload()
    {
        _stop.Cancel();
        _translator?.Dispose();
        _translator = null;
        EndSentence();
        _before.Clear();
        _segments.Clear();
        _playing = false;
    }

    private static float[] Join(List<float[]> frames) => [.. frames.SelectMany(f => f)];

    public void Dispose() { lock (_gate) { _on = false; Unload(); } }
}
