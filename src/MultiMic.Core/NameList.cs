namespace MultiMic.Core;

/// <summary>Names the user says, learned from the conversation. Thread-safe.</summary>
public sealed class NameList
{
    private const int Most = 300, Trusted = 2;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, int> _seen = new(StringComparer.OrdinalIgnoreCase);

    public NameList(IReadOnlyDictionary<string, int>? known = null) { if (known is not null) foreach (var (name, count) in known) _seen[name] = count; }

    public Dictionary<string, int> All { get { lock (_gate) return new(_seen); } }

    /// <summary>Takes a reply like "Arjun, Rahul". False when it held nothing usable.</summary>
    public bool Add(string reply)
    {
        bool any = false;
        lock (_gate)
        {
            foreach (string name in reply.Split([',', '\n', ';'], StringSplitOptions.RemoveEmptyEntries).Select(n => n.Trim(' ', '.', '-', '*', '"')).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (name.Length is < 3 or > 30 || name[0] < 0x250 && !char.IsUpper(name[0]) || name.Count(c => c == ' ') > 2
                    || !name.All(c => char.IsLetterOrDigit(c) || char.IsBetween(c, '\u0900', '\u097F') || c is ' ' or '-' or '.' or '\'')
                    || name.Equals("NONE", StringComparison.OrdinalIgnoreCase)) continue;
                _seen[name] = _seen.GetValueOrDefault(name) + 1;
                any = true;
            }
            while (_seen.Count > Most) _seen.Remove(_seen.MinBy(n => n.Value).Key);
        }
        return any;
    }

    /// <summary>The names said most. One heard a single time may have been misheard and does not count yet.</summary>
    public string[] Top(int count)
    {
        lock (_gate) return [.. _seen.Where(n => n.Value >= Trusted).OrderByDescending(n => n.Value).Take(count).Select(n => n.Key)];
    }
}
