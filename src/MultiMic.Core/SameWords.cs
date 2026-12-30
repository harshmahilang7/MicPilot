namespace MultiMic.Core;

/// <summary>Compares what should have been said with what was heard.</summary>
public static class SameWords
{
    /// <summary>1 when the words are the same; missing, wrong and extra words all count against it.</summary>
    public static double Score(string wanted, string heard)
    {
        string[] a = Words(wanted), b = Words(heard);
        if (a.Length == 0) return b.Length == 0 ? 1 : 0;
        var row = Enumerable.Range(0, b.Length + 1).ToArray();
        for (int i = 1; i <= a.Length; i++)
        {
            int before = row[0];
            row[0] = i;
            for (int j = 1; j <= b.Length; j++)
            {
                int here = Math.Min(Math.Min(row[j], row[j - 1]) + 1, before + (a[i - 1] == b[j - 1] ? 0 : 1));
                (before, row[j]) = (row[j], here);
            }
        }
        return Math.Max(0, 1 - row[^1] / (double)a.Length);
    }

    private static string[] Words(string s) =>
        new string([.. s.ToLowerInvariant().Where(c => c != '\'').Select(c => char.IsLetterOrDigit(c) || char.GetUnicodeCategory(c) is System.Globalization.UnicodeCategory.NonSpacingMark or System.Globalization.UnicodeCategory.SpacingCombiningMark ? c : ' ')])
            .Replace("okay", "ok").Split(' ', StringSplitOptions.RemoveEmptyEntries);
}
