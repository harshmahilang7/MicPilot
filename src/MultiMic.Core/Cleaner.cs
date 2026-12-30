namespace MultiMic.Core;

/// <param name="Score">How well the voice made from it works: 0 not at all, null not tried yet.</param>
public sealed record Clip(string Name, long Bytes, double? Score);

/// <summary>Decides which collected voice clips are worthless. Everything it does not know well stays.</summary>
public static class Cleaner
{
    private const int KeepBest = 20;

    /// <param name="limit">In bytes; 0 for no limit.</param>
    public static string[] Worthless(IReadOnlyCollection<Clip> clips, long limit)
    {
        // Only clips named by the app itself; a recording the user put there is theirs.
        Clip[] judged = [.. clips.Where(c => c.Score is not null && c.Name.Contains(" pitch ") && c.Name.Contains(" moves "))];
        var gone = judged.Where(c => c.Score <= 0).ToList();
        long size = clips.Sum(c => c.Bytes) - gone.Sum(c => c.Bytes);
        if (limit > 0 && size > limit * 0.8)
            foreach (Clip c in judged.Where(c => c.Score > 0).OrderByDescending(c => c.Score).Skip(KeepBest).Reverse())
            {
                if (size <= limit * 0.6) break;
                gone.Add(c);
                size -= c.Bytes;
            }
        return [.. gone.Select(c => c.Name)];
    }
}
