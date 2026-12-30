namespace MultiMic.Core;

/// <summary>
/// Tells the people of a meeting apart by their voices: Person 1, Person 2, in the order in which
/// they first speak. Measured on Hindi speech: two seconds of the same voice match by 0.5 to 0.9,
/// other voices mostly stay below 0.5; about one second is too short to be sure of a new person.
/// </summary>
public sealed class People
{
    private const double Perhaps = 0.3, Enough = 1.8;
    private readonly List<float[]> _voices; // sums, so that a voice becomes surer the more is heard

    /// <param name="known">The voices of an earlier part of the same meeting.</param>
    public People(float[][]? known = null) => _voices = [.. known ?? []];

    public int Count => _voices.Count;
    /// <summary>Each at unit length.</summary>
    public float[][] Voices => [.. _voices.Select(v => { float size = MathF.Sqrt(v.Sum(x => x * x)) + 1e-9f; return v.Select(x => x / size).ToArray(); })];

    /// <summary>One number for each piece, from 1; 0 when it cannot be told.</summary>
    /// <param name="pieces">In the order they were spoken: length, and what the voice is like (unit length), if known.</param>
    public int[] Tell(IReadOnlyList<(double Seconds, float[]? Like)> pieces)
    {
        int known = _voices.Count;
        var who = Enumerable.Repeat(-1, pieces.Count).ToArray();
        // The longest first: they say most surely who is there.
        foreach (int i in Enumerable.Range(0, pieces.Count).Where(i => pieces[i].Like is { Length: > 0 }).OrderByDescending(i => pieces[i].Seconds))
        {
            float[] like = pieces[i].Like!;
            (int best, double match) = Nearest(like);
            bool sure = pieces[i].Seconds >= Enough;
            if (best < 0 || sure && match < Same(pieces[i].Seconds)) { _voices.Add([.. like]); who[i] = _voices.Count - 1; continue; }
            if (!sure && match < Perhaps) continue;
            who[i] = best;
            if (sure) for (int k = 0; k < like.Length; k++) _voices[best][k] += like[k];
        }
        // New people are numbered in the order they speak, not by who spoke longest.
        int[] fresh = [.. who.Where(w => w >= known).Distinct()];
        float[][] sums = [.. fresh.Select(f => _voices[f])];
        for (int n = 0; n < fresh.Length; n++) _voices[known + n] = sums[n];
        // What is too short belongs most likely to who spoke just before.
        int last = 0;
        for (int i = 0; i < who.Length; i++) who[i] = last = who[i] < 0 ? last : (who[i] >= known ? known + Array.IndexOf(fresh, who[i]) : who[i]) + 1;
        return who;
    }

    /// <summary>Whole sentences: the same voice from 0.74, others up to 0.62. Short ones say less.</summary>
    private static double Same(double seconds) => Math.Clamp(0.5 + 0.05 * (seconds - 2), 0.5, 0.66);

    private (int, double) Nearest(float[] like)
    {
        (int best, double match) = (-1, -1);
        for (int v = 0; v < _voices.Count; v++)
        {
            double dot = 0, size = 0;
            for (int k = 0; k < like.Length; k++) { dot += (double)like[k] * _voices[v][k]; size += (double)_voices[v][k] * _voices[v][k]; }
            dot /= Math.Sqrt(size) + 1e-9;
            if (dot > match) (best, match) = (v, dot);
        }
        return (best, match);
    }
}
