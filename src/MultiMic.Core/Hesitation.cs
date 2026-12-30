namespace MultiMic.Core;

/// <summary>Judges English as the speech model wrote it down: it ends finished sentences with a mark.</summary>
public static class Hesitation
{
    private static readonly HashSet<string> Fillers = new(StringComparer.OrdinalIgnoreCase) { "um", "umm", "uh", "uhh", "uhm", "er", "erm", "ah", "hmm", "hm", "mm" };

    /// <summary>"I think we should": the speaker is looking for words. Hindi is often written without a mark, so it never counts.</summary>
    public static bool Unfinished(string heard)
    {
        string text = heard.TrimEnd();
        return OnlySounds(text) || text.Any(char.IsLetter) && !text.Any(c => c > 0x24F && char.IsLetter(c)) && !(text[^1] is '.' or '?' or '!') || text.EndsWith("...", StringComparison.Ordinal);
    }

    /// <summary>Nothing but "um" and the like.</summary>
    public static bool OnlySounds(string heard)
    {
        string[] words = heard.Split([' ', ',', '.', '?', '!', '-'], StringSplitOptions.RemoveEmptyEntries);
        return words.Length > 0 && words.All(Fillers.Contains);
    }
}
