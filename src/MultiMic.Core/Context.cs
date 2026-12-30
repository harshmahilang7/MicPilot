namespace MultiMic.Core;

/// <summary>
/// What the user said just before, so that "isliye nahin uthaya" is understood. Only in memory,
/// only the last minute.
/// </summary>
public sealed class Context
{
    private const int Lines = 3;
    private const long KeepMs = 60_000;
    private readonly List<(string Text, long At)> _said = [];

    /// <summary>The text to translate, with what came before it, if anything.</summary>
    public string With(string heard, long now)
    {
        _said.RemoveAll(s => now - s.At > KeepMs);
        // A sentence is heard anew each time the user goes on after a short pause.
        if (_said.Count > 0 && SameStart(_said[^1].Text, heard)) _said.RemoveAt(_said.Count - 1);
        string before = string.Join('\n', _said.TakeLast(Lines).Select(s => s.Text));
        _said.Add((heard, now));
        if (_said.Count > Lines + 1) _said.RemoveAt(0);
        return before.Length == 0 ? heard : $"Said just before:\n{before}\n\nTranslate only this:\n{heard}";
    }

    private static bool SameStart(string earlier, string now)
    {
        string a = Learned.Plain(earlier), b = Learned.Plain(now);
        int letters = Math.Max(4, a.Length * 2 / 3); // the last word may have been cut off and heard differently
        return a.Length >= 4 && b.Length >= a.Length - 3 && b.Length >= letters && b.StartsWith(a[..Math.Min(letters, a.Length)], StringComparison.Ordinal);
    }
}
