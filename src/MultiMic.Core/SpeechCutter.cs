namespace MultiMic.Core;

/// <summary>Cuts a stream into pieces of speech at pauses, without the silence in between.</summary>
public sealed class SpeechCutter
{
    private const int Before = 20, EndPause = 60, LeastSpeech = 40, Long = 1800, LongPause = 15, Longest = 2700; // frames of 10 ms
    private readonly Queue<float[]> _before = new();
    private List<float[]> _piece = [];
    private int _onset, _spoken, _silence;
    private bool _talking;

    /// <summary>Returns a finished piece, 48 kHz, or null.</summary>
    public float[]? Feed(float[] frame, bool voice)
    {
        if (!_talking)
        {
            _before.Enqueue(frame);
            if (_before.Count > Before) _before.Dequeue();
            _onset = voice ? _onset + 1 : 0;
            if (_onset < 3) return null;
            (_talking, _spoken, _silence) = (true, _onset, 0);
            _piece = [.. _before];
            _before.Clear();
            return null;
        }
        _piece.Add(frame);
        if (voice) { _spoken++; _silence = 0; } else _silence++;
        return _silence >= EndPause || _piece.Count >= Long && _silence >= LongPause || _piece.Count >= Longest ? Finish() : null;
    }

    /// <summary>Ends the piece in progress.</summary>
    public float[]? Finish()
    {
        float[]? result = _talking && _spoken >= LeastSpeech ? [.. _piece.SelectMany(f => f)] : null;
        (_talking, _onset) = (false, 0);
        _piece = [];
        return result;
    }
}
