namespace MultiMic.Core;

/// <param name="Id">A real mic that an app records from without going through MicPilot.</param>
public readonly record struct DirectMic(string Id, bool Muted);

/// <summary>
/// Makes the global mute reach apps that record straight from a real mic, by muting that mic in
/// Windows, and undoes only what it did itself: a mic the user or a headset button muted stays so.
/// Not app by app: current Windows versions mute a mic for everyone when one app is muted, and
/// remember it for an app that closes meanwhile, which left the mic dead.
/// </summary>
/// <param name="held">What an earlier run had muted and could not give back.</param>
public sealed class MicMuteKeeper(IEnumerable<string> held)
{
    private readonly HashSet<string> _held = [.. held];

    /// <summary>Muted by us and not given back yet. Must survive a crash.</summary>
    public IReadOnlyCollection<string> Held => _held;

    /// <summary>Which mics to change now, and to what.</summary>
    /// <param name="used">Mics other apps record from.</param>
    /// <param name="present">Every real mic that is connected.</param>
    public IReadOnlyDictionary<string, bool> Update(bool muteAll, IReadOnlyList<DirectMic> used, IReadOnlyCollection<string> present)
    {
        var changes = new Dictionary<string, bool>();
        if (muteAll)
        {
            foreach (DirectMic m in used) if (!m.Muted) { changes[m.Id] = true; _held.Add(m.Id); }
            return changes;
        }
        foreach (string id in _held) if (present.Contains(id)) changes[id] = false; // also when the app is gone
        _held.ExceptWith(changes.Keys);
        return changes;
    }
}
