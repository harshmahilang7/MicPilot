using System.Text.RegularExpressions;

namespace MultiMic.Core;

/// <summary>The people in written notes: "**15:11 Person 1:** ...". The user puts in who they are.</summary>
public static partial class NotePeople
{
    public static string[] In(string notes) => [.. Speaker().Matches(notes).Select(m => m.Groups[2].Value).Where(n => n != "Me").Distinct()];

    /// <summary>All at once, so that two people can also swap names.</summary>
    public static string Rename(string notes, IReadOnlyCollection<(string Was, string Is)> names)
    {
        string Now(string was) => names.FirstOrDefault(n => n.Was == was) is { Is: { } now } ? now.Replace("*", "").Replace(":", "") : was;
        // In the summary too, but there only "Person 1", which cannot be an ordinary word.
        return Anywhere().Replace(notes, m => m.Groups[1].Success ? $"**{m.Groups[1].Value} {Now(m.Groups[2].Value)}:**" : Now(m.Value));
    }

    [GeneratedRegex(@"\*\*(\d\d:\d\d) ([^*:\r\n]+):\*\*")] private static partial Regex Speaker();
    [GeneratedRegex(@"\*\*(\d\d:\d\d) ([^*:\r\n]+):\*\*|\bPerson \d+\b")] private static partial Regex Anywhere();
}
