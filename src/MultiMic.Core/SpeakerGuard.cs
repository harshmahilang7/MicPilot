namespace MultiMic.Core;

/// <summary>
/// Second line of defence behind voice isolation, which can mistake a similar voice for the user
/// while that person speaks alone. Decides from how well recent speech matches the user.
/// Normally open, so the user's first words are never cut. While someone with a similar voice is
/// around it is wary: after a longer pause, or after that person, the user must first be recognised
/// again, which takes about a quarter second.
/// </summary>
public sealed class SpeakerGuard
{
    private const double WarySeconds = 60, SureSeconds = 0.7, LongPause = 1.5, Plain = 0.15;
    private const int SureAnswers = 5; // half a second more: the user's own voice is misjudged for shorter
    private double _waryLeft;
    private int _otherInARow, _doubts;

    public bool Open { get; private set; } = true;

    /// <param name="match">1 is the same voice, around 0 is unrelated.</param>
    /// <param name="seconds">How much speech that is based on. Short pieces match less well.</param>
    public void Answer(double match, double seconds)
    {
        // Measured on Hindi speakers of similar voice: from 0.7 s on, the two never overlapped.
        (double close, double open) = seconds switch
        {
            < 0.35 => (0.15, 0.30),
            < 0.5 => (0.25, 0.33),
            < SureSeconds => (0.28, 0.35),
            _ => (0.36, 0.42),
        };
        if (match < close)
        {
            // A tiny piece says little; it only counts while someone else is known to be around.
            if (seconds < 0.35 && _waryLeft <= 0) return;
            // The user's own voice is misjudged for a moment now and then. Unless it is plainly someone
            // else, or someone else is known to be around, a second opinion 0.1 s later is awaited.
            if (Open && _waryLeft <= 0 && match >= Plain && ++_doubts < 2) return;
            Open = false;
            // Being wary cuts the start of every sentence, so it takes solid evidence.
            _otherInARow = seconds >= SureSeconds ? _otherInARow + 1 : 0;
            if (_otherInARow >= SureAnswers) _waryLeft = WarySeconds;
            return;
        }
        _otherInARow = _doubts = 0;
        if (match >= open) Open = true;
    }

    /// <summary>The next words may be another person's. After a short pause it stays as it was.</summary>
    public void Paused(double seconds)
    {
        if (_waryLeft <= 0) Open = true;
        else if (seconds >= LongPause) Open = false;
    }

    public void Elapse(double seconds) => _waryLeft -= seconds;
}
