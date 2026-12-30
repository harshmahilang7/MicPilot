namespace MultiMic.Core;

public sealed record SelectorOptions
{
    /// <summary>How long a challenger must win while the current mic is still in use.</summary>
    public double HoldMs { get; init; } = 300;
    /// <summary>Switch time when the current mic hears nothing, so first words are not lost.</summary>
    public double FastSwitchMs { get; init; } = 40;
    /// <summary>
    /// The same, towards a less preferred mic. Longer, because a table mic also hears keys, clicks
    /// and speakers while the user, wearing the headset, is just silent.
    /// </summary>
    public double FastSwitchDownMs { get; init; } = 170;
    /// <summary>A less preferred mic must hear at least this much to take over.</summary>
    public float SwitchDownSnrDb { get; init; } = 10;
    /// <summary>The current mic counts as in use for this long after its last voice.</summary>
    public double PauseMs { get; init; } = 500;
    /// <summary>Advantage, in dB of SNR, of each priority step.</summary>
    public float PriorityStepDb { get; init; } = 6;
    /// <summary>Silence after which the worn mic is used again.</summary>
    public double ReturnMs { get; init; } = 3000;
    /// <summary>A challenger must beat the current mic by this much.</summary>
    public float SwitchMarginDb { get; init; } = 3;
    /// <summary>Below this SNR the current mic is considered to hear nothing.</summary>
    public float QuietSnrDb { get; init; } = 6;
    /// <summary>
    /// At or above this SNR the current mic is still picking the user up, even when the voice
    /// detector misses a few syllables. It can then only lose to a clearly better mic.
    /// </summary>
    public float HearingSnrDb { get; init; } = 10;
}

/// <param name="Rank">0 is the most preferred mic.</param>
/// <param name="Usable">False when unplugged, stalled or faulty.</param>
public readonly record struct MicState(string Id, int Rank, bool Usable, bool IsVoice, float SnrDb);

/// <summary>Decides which single mic is live. Pure logic: time is passed in, no audio or clock.</summary>
public sealed class SourceSelector(SelectorOptions? options = null)
{
    private const double SilentMs = 180;
    private const double VoiceGapMs = 60; // detector flicker that does not end a run of speech

    private sealed class Track
    {
        public double VoiceRunMs;
        public double SinceVoiceMs = double.PositiveInfinity;
        public double SinceSignalMs = double.PositiveInfinity;
        public double WinningMs;
        public float SmoothSnrDb;
    }

    private readonly Dictionary<string, Track> _tracks = [];
    public SelectorOptions Options { get; set; } = options ?? new();
    public string? ActiveId { get; private set; }

    /// <summary>How long the user had been speaking unheard when the mic was last changed; 0 if they were heard all along.</summary>
    public double MissedMs { get; private set; }

    /// <summary>When set and usable, this mic is always used.</summary>
    public string? ForcedId { get; set; }

    /// <summary>
    /// The mic of the headphones the user is listening through, so most likely wearing. Used
    /// whenever nobody speaks, and returned to after a while on another mic.
    /// </summary>
    public string? WornId { get; set; }

    /// <summary>
    /// The worn mic hears nothing although the user speaks: broken, muted or not plugged in. It is
    /// then not returned to, which would cut the start of every sentence, until it hears speech.
    /// </summary>
    public bool WornIsDeaf { get; private set; }
    private double _unheardMs;

    /// <summary>Set while the voice heard is not the user's: such a voice must not decide the mic.</summary>
    public bool Hold { get; set; }

    public string? Update(IReadOnlyList<MicState> mics, double elapsedMs)
    {
        foreach (string gone in _tracks.Keys.Where(id => !mics.Any(m => m.Id == id)).ToList())
            _tracks.Remove(gone);
        foreach (MicState mic in mics) UpdateTrack(mic, elapsedMs);

        JudgeWornMic(mics, elapsedMs);

        if (ForcedId is not null && mics.Any(m => m.Id == ForcedId && m.Usable))
            return Activate(ForcedId);

        MicState? current = Find(mics, ActiveId);
        if (current is not { Usable: true } active)
            return Activate(BestReplacement(mics));
        if (Hold)
        {
            foreach (Track t in _tracks.Values) t.WinningMs = 0;
            return ActiveId;
        }

        Track activeTrack = _tracks[active.Id];
        if (active.Id != WornId && !WornIsDeaf && activeTrack.SinceVoiceMs > Options.ReturnMs && Find(mics, WornId) is { Usable: true })
            return Activate(WornId);

        bool inUse = activeTrack.SinceVoiceMs <= Options.PauseMs;
        bool activeHearing = Math.Min(activeTrack.SinceVoiceMs, activeTrack.SinceSignalMs) <= VoiceGapMs;

        MicState? winner = null;
        foreach (MicState mic in mics)
        {
            if (mic.Id == active.Id) continue;
            Track track = _tracks[mic.Id];
            bool down = mic.Rank > active.Rank;
            bool speaking = mic.Usable && track.VoiceRunMs > 0 && (!down || track.SmoothSnrDb >= Options.SwitchDownSnrDb);
            bool beats = speaking && (!activeHearing ||
                Score(mic) > Score(active) + Options.SwitchMarginDb);
            // Towards a less preferred mic only actual voice counts, not the gaps of broken-up noises.
            track.WinningMs = !beats ? 0 : track.WinningMs + (down && !mic.IsVoice ? 0 : elapsedMs);

            bool activeHearsNothing = !inUse && active.SnrDb < Options.QuietSnrDb;
            // Silent since a few syllables while someone goes on speaking elsewhere: a mic that was muted or unplugged.
            activeHearsNothing |= active.SnrDb < Options.QuietSnrDb && Math.Min(activeTrack.SinceVoiceMs, activeTrack.SinceSignalMs) > SilentMs;
            double needed = !activeHearsNothing ? Options.HoldMs : down ? Options.FastSwitchDownMs : Options.FastSwitchMs;
            if (track.WinningMs >= needed && (winner is null || Score(mic) > Score(winner.Value)))
                winner = mic;
        }
        if (winner is null) return ActiveId;
        // What was said since the current mic went silent, also when that happened in the middle of a sentence.
        double silentMs = Math.Min(activeTrack.SinceVoiceMs, activeTrack.SinceSignalMs);
        double missed = active.SnrDb < Options.QuietSnrDb ? Math.Min(600, Math.Min(_tracks[winner.Value.Id].VoiceRunMs, silentMs) + 60) : 0;
        Activate(winner.Value.Id);
        MissedMs = missed;
        return ActiveId;
    }

    private void JudgeWornMic(IReadOnlyList<MicState> mics, double elapsedMs)
    {
        if (Find(mics, WornId) is not { } worn) { (WornIsDeaf, _unheardMs) = (false, 0); return; }
        if (_tracks[worn.Id].VoiceRunMs >= 200) { (WornIsDeaf, _unheardMs) = (false, 0); return; }
        // Clear speech elsewhere while the worn mic picks up nothing at all.
        bool elsewhere = !Hold && mics.Any(m => m.Id != worn.Id && m.Usable && m.IsVoice && m.SnrDb >= Options.SwitchDownSnrDb);
        if (elsewhere && worn.SnrDb < Options.QuietSnrDb) _unheardMs += elapsedMs;
        if (_unheardMs >= 1000) WornIsDeaf = true;
    }

    private void UpdateTrack(MicState mic, double elapsedMs)
    {
        if (!_tracks.TryGetValue(mic.Id, out Track? t)) _tracks[mic.Id] = t = new Track();
        bool signal = mic.Usable && (mic.IsVoice || mic.SnrDb >= Options.HearingSnrDb);
        if (signal)
        {
            // About 300 ms of smoothing, so single loud syllables do not decide.
            t.SmoothSnrDb = t.SinceSignalMs > Options.PauseMs ? mic.SnrDb : t.SmoothSnrDb + (mic.SnrDb - t.SmoothSnrDb) * 0.03f;
            t.SinceSignalMs = 0;
        }
        else t.SinceSignalMs += elapsedMs;

        if (mic.Usable && mic.IsVoice)
        {
            t.SinceVoiceMs = 0;
            t.VoiceRunMs += elapsedMs;
        }
        else
        {
            t.SinceVoiceMs += elapsedMs;
            if (!mic.Usable || t.SinceVoiceMs > VoiceGapMs) t.VoiceRunMs = 0;
        }
    }

    private float Score(MicState mic) => _tracks[mic.Id].SmoothSnrDb - mic.Rank * Options.PriorityStepDb;

    /// <summary>A speaking mic if there is one, else the worn one, else the least preferred (table) mic.</summary>
    private string? BestReplacement(IReadOnlyList<MicState> mics)
    {
        var usable = mics.Where(m => m.Usable).ToList();
        if (usable.Count == 0) return null;
        var speaking = usable.Where(m => _tracks[m.Id].VoiceRunMs > 0).ToList();
        return speaking.Count > 0 ? speaking.MaxBy(Score).Id
            : !WornIsDeaf && usable.Any(m => m.Id == WornId) ? WornId : usable.MaxBy(m => m.Rank).Id;
    }

    private string? Activate(string? id)
    {
        if (id != ActiveId)
        {
            ActiveId = id;
            MissedMs = 0;
            foreach (Track t in _tracks.Values) t.WinningMs = 0;
        }
        return id;
    }

    private static MicState? Find(IReadOnlyList<MicState> mics, string? id)
    {
        foreach (MicState m in mics) if (m.Id == id) return m;
        return null;
    }
}
