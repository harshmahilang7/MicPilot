using MultiMic.Core;

namespace MultiMic.Voice;

/// <summary>
/// Listens to the isolated sound and silences it when it is not the registered person. The
/// recognition runs on its own thread, so it never delays the sound.
/// </summary>
public sealed class SpeakerWatch : IDisposable
{
    private const int Rate = VoiceIsolator.SampleRate, Block = Rate / 100;
    private const int Longest = Rate, Shortest = Rate / 4, Every = Rate / 10, PauseBlocks = 30;
    private const float RampPerSample = 1f / Block;

    private readonly SpeakerModel _model;
    private readonly float[] _person;
    private readonly SpeakerGuard _guard = new();
    private readonly AutoResetEvent _work = new(false);
    private readonly Lock _gate = new();
    private readonly List<float> _speech = [], _pending = [];
    private readonly Thread _thread;
    private float[]? _question;
    private float _gain = 1, _loud, _usual;
    private int _sinceAsked, _silence, _turn;
    private volatile bool _open = true, _stop;

    /// <summary>For tests: answers at once and reports each match.</summary>
    public Action<double, double, bool>? Trace { get; init; }

    /// <summary>For tests: the guard opened or closed.</summary>
    public Action<bool, double>? Changed { get; init; }

    public SpeakerWatch(string model, float[] recording)
    {
        _model = new SpeakerModel(model);
        float[]? sum = null;
        for (int at = 0; at + Rate * 3 / 2 <= recording.Length; at += Rate / 2)
            if (_model.Describe(recording.AsSpan(at, Rate * 3 / 2)) is { } v) sum = sum is null ? v : [.. sum.Zip(v, (x, y) => x + y)];
        _person = SpeakerModel.Unit(sum ?? throw new InvalidOperationException("The recording is too short"));
        _thread = new Thread(Recognise) { IsBackground = true, Name = "Speaker recognition" };
        _thread.Start();
    }

    public void Process(Span<float> samples)
    {
        foreach (float s in samples)
        {
            _pending.Add(s);
            if (_pending.Count == Block) { Listen(); _pending.Clear(); }
        }
        float target = _open ? 1 : 0;
        foreach (ref float s in samples)
        {
            _gain += Math.Clamp(target - _gain, -RampPerSample, RampPerSample);
            s *= _gain;
        }
    }

    private void Listen()
    {
        float power = 0;
        foreach (float s in _pending) power += s * s;
        power /= Block;
        _loud = Math.Max(power, _loud * 0.993f); // falls 3 dB per second
        _usual = Math.Max(power, _usual * 0.9998f); // falls 0.09 dB per second: how loud speech is here
        lock (_gate) _guard.Elapse(Block / (double)Rate);
        if (power < Math.Max(1e-6f, Math.Max(_loud * 0.03f, _usual * 0.002f))) // after a long pause, soft noise is not a person
        {
            _silence++;
            if (_silence == 150) lock (_gate) { _guard.Paused(1.5); _open = _guard.Open; }
            if (_silence != PauseBlocks) return;
            _speech.Clear();
            _sinceAsked = 0;
            lock (_gate) { _turn++; _question = null; _guard.Paused(0.3); _open = _guard.Open; }
            return;
        }
        _silence = 0;
        _speech.AddRange(_pending);
        if (_speech.Count > Longest) _speech.RemoveRange(0, _speech.Count - Longest);
        _sinceAsked += Block;
        if (_speech.Count < Shortest || _sinceAsked < Every) return;
        _sinceAsked = 0;
        lock (_gate) _question = [.. _speech];
        if (Trace is null) _work.Set(); else Answer();
    }

    private void Recognise()
    {
        while (_work.WaitOne() && !_stop) Answer();
    }

    private void Answer()
    {
        float[]? question; int turn;
        lock (_gate) { question = _question; turn = _turn; _question = null; }
        if (question is null || _model.Describe(question) is not { } voice) return;
        double match = SpeakerModel.Match(_person, voice), seconds = question.Length / (double)Rate;
        lock (_gate)
        {
            if (turn != _turn) return;
            _guard.Answer(match, seconds);
            if (_open != _guard.Open) Changed?.Invoke(_guard.Open, match);
            _open = _guard.Open;
        }
        Trace?.Invoke(match, seconds, _open);
    }

    public void Dispose()
    {
        _stop = true;
        _work.Set();
        _thread.Join();
        _model.Dispose();
    }
}
