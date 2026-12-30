using System.Text.RegularExpressions;

namespace MultiMic.Core;

/// <summary>Rules about which endpoints are real mics and their default order.</summary>
public static partial class MicPolicy
{
    private static readonly string[] VirtualNames =
        ["cable", "voicemeeter", "virtual", "stereo mix", "what u hear", "multimic", "micpilot", "steam streaming"];

    public static bool IsVirtual(string name) =>
        VirtualNames.Any(v => name.Contains(v, StringComparison.OrdinalIgnoreCase));

    public static bool IsBluetooth(string enumerator) =>
        enumerator.StartsWith("BTH", StringComparison.OrdinalIgnoreCase);

    /// <summary>Windows renames a device to "2- Name" on another USB port. Settings must survive that.</summary>
    /// <summary>
    /// Whether a mic and an output are one device, for example "Headset (My Buds)" and
    /// "Headphones (My Buds)". Windows sometimes adds "Hands-Free" to one of them.
    /// </summary>
    public static bool SameDevice(string mic, string output)
    {
        string a = Inside(mic), b = Inside(output);
        return a.Length > 0 && (a == b || a.StartsWith(b + " ", StringComparison.Ordinal) || b.StartsWith(a + " ", StringComparison.Ordinal));

        static string Inside(string name)
        {
            name = StableName(name);
            int open = name.IndexOf('('), close = name.LastIndexOf(')');
            return open >= 0 && close > open ? name[(open + 1)..close].Trim() : "";
        }
    }

    public static string StableName(string name) => PortPrefix().Replace(name, "(");

    /// <summary>Default order: 3.5 mm jack, then Bluetooth, then USB (usually the desk mic).</summary>
    public static int DefaultOrder(string name, bool bluetooth) =>
        name.Contains("Realtek", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("High Definition Audio", StringComparison.OrdinalIgnoreCase) ? 0
        : bluetooth ? 1 : 2;

    [GeneratedRegex(@"\(\d+- ")]
    private static partial Regex PortPrefix();
}
