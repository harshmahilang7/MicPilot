namespace MultiMic.Core;

public enum TalkMode { Toggle, PushToTalk }

/// <summary>Decides whether the voice may pass. Thread-safe; time is passed in.</summary>
public sealed class MuteController
{
    private readonly Lock _gate = new();
    private TalkMode _mode;
    private bool _muted, _held;
    private double _releaseLeftMs;

    public double ReleaseDelayMs { get; set; } = 200;

    public TalkMode Mode
    {
        get { lock (_gate) return _mode; }
        set { lock (_gate) { _mode = value; _held = false; _releaseLeftMs = 0; } }
    }

    /// <summary>Global mute. Wins over push-to-talk.</summary>
    public bool Muted
    {
        get { lock (_gate) return _muted; }
        set { lock (_gate) _muted = value; }
    }

    public bool Held { get { lock (_gate) return _held; } }

    public void ToggleMute() { lock (_gate) _muted = !_muted; }

    public void SetTalkKey(bool down)
    {
        lock (_gate)
        {
            if (_held && !down) _releaseLeftMs = ReleaseDelayMs;
            _held = down;
        }
    }

    /// <summary>Advances time and tells whether the voice passes.</summary>
    public bool Update(double elapsedMs)
    {
        lock (_gate)
        {
            bool talking = _held || _releaseLeftMs > 0;
            if (!_held) _releaseLeftMs = Math.Max(0, _releaseLeftMs - elapsedMs);
            return !_muted && (_mode == TalkMode.Toggle || talking);
        }
    }
}
