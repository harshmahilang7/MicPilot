namespace MultiMic.Core;

[Flags]
public enum KeyModifiers { None = 0, Ctrl = 1, Alt = 2, Shift = 4, Win = 8 }

/// <summary>A key or mouse button with modifiers, written like "Ctrl+Alt+M" or "XButton1".</summary>
public readonly record struct Hotkey(KeyModifiers Modifiers, int Key)
{
    private static readonly Dictionary<string, int> Named = new(StringComparer.OrdinalIgnoreCase)
    {
        ["MButton"] = 4, ["XButton1"] = 5, ["XButton2"] = 6, ["Tab"] = 9, ["CapsLock"] = 0x14, ["Space"] = 0x20,
        ["PageUp"] = 0x21, ["PageDown"] = 0x22, ["End"] = 0x23, ["Home"] = 0x24, ["Insert"] = 0x2D, ["Delete"] = 0x2E,
        ["ScrollLock"] = 0x91, ["Pause"] = 0x13, ["`"] = 0xC0,
        ["Ctrl"] = 0x11, ["Alt"] = 0x12, ["Shift"] = 0x10,
    };

    public bool IsMouse => Key is 4 or 5 or 6;

    /// <summary>Pressed all the time while writing, so unsuitable without Ctrl or Alt.</summary>
    public bool IsTypingKey => (Modifiers & ~KeyModifiers.Shift) == 0 && (Key is >= '0' and <= '9' or >= 'A' and <= 'Z' or 9 or 0x20 or 0x2E or 0xC0 or 0x14
        || Modifiers == 0 && Key is >= 0x10 and <= 0x12 or >= 0x21 and <= 0x24);

    /// <summary>The form <see cref="TryParse"/> reads; empty for a key that is not supported.</summary>
    public override string ToString()
    {
        int key = Key;
        string? name = key switch
        {
            >= '0' and <= '9' or >= 'A' and <= 'Z' => ((char)key).ToString(),
            >= 0x70 and <= 0x87 => $"F{key - 0x6F}",
            >= 0x60 and <= 0x69 => $"Num{key - 0x60}",
            _ => Named.FirstOrDefault(n => n.Value == key).Key,
        };
        if (name is null) return "";
        string text = "";
        foreach (KeyModifiers m in new[] { KeyModifiers.Ctrl, KeyModifiers.Alt, KeyModifiers.Shift, KeyModifiers.Win })
            if ((Modifiers & m) != 0) text += m + "+";
        return text + name;
    }

    public static bool TryParse(string? text, out Hotkey hotkey)
    {
        hotkey = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        string[] parts = text.Split('+', StringSplitOptions.TrimEntries);
        var modifiers = KeyModifiers.None;
        foreach (string part in parts[..^1])
        {
            if (!Enum.TryParse(part, true, out KeyModifiers m) || m == KeyModifiers.None) return false;
            modifiers |= m;
        }
        string name = parts[^1];
        int key;
        if (name.Length == 1 && char.IsAsciiLetterOrDigit(name[0])) key = char.ToUpperInvariant(name[0]);
        else if (name.Length is 2 or 3 && name[0] is 'F' or 'f' && int.TryParse(name[1..], out int f) && f is >= 1 and <= 24) key = 0x6F + f;
        else if (name.StartsWith("Num", StringComparison.OrdinalIgnoreCase) && name.Length == 4 && char.IsAsciiDigit(name[3])) key = 0x60 + name[3] - '0';
        else if (!Named.TryGetValue(name, out key)) return false;
        hotkey = new Hotkey(modifiers, key);
        return true;
    }
}

/// <summary>Turns raw key events into "toggle pressed", "camera pressed" and "talk key down/up".</summary>
public sealed class HotkeyTracker
{
    private readonly HashSet<int> _down = [];
    private bool _talking;

    public Hotkey? Toggle { get; set; }
    public Hotkey? Talk { get; set; }
    public Hotkey? Camera { get; set; }
    public Hotkey? Mode { get; set; }
    public event Action? ModePressed;
    public event Action? CameraPressed;
    public event Action? TogglePressed;
    public event Action<bool>? TalkChanged;

    public void OnKey(int key, bool down)
    {
        bool repeat = down && !_down.Add(key);
        if (!down) _down.Remove(key);
        if (repeat) return;

        KeyModifiers held = Held();
        // Exact modifiers for toggle, so Ctrl+Alt+Shift+M stays free for other apps.
        if (down && Toggle is { } t && key == t.Key && held == t.Modifiers) TogglePressed?.Invoke();
        if (down && Camera is { } c && key == c.Key && held == c.Modifiers) CameraPressed?.Invoke();
        if (down && Mode is { } s && key == s.Key && held == s.Modifiers) ModePressed?.Invoke();

        // Extra modifiers are fine for talk: in a game Shift or Ctrl is often held as well.
        bool talking = Talk is { } p && _down.Contains(p.Key) && (held & p.Modifiers) == p.Modifiers;
        if (talking != _talking) TalkChanged?.Invoke(_talking = talking);
    }

    /// <summary>
    /// Drops keys that are no longer physically down. Windows hides key releases that happen on
    /// the lock screen or an admin prompt, which would leave the mic open.
    /// </summary>
    public void ReleaseStale(Func<int, bool> isDown)
    {
        if (_down.Count == 0) return;
        foreach (int key in _down.Where(k => !isDown(k)).ToList()) OnKey(key, false);
    }

    private KeyModifiers Held() =>
        (_down.Contains(0x11) ? KeyModifiers.Ctrl : 0) | (_down.Contains(0x12) ? KeyModifiers.Alt : 0) |
        (_down.Contains(0x10) ? KeyModifiers.Shift : 0) | (_down.Contains(0x5B) || _down.Contains(0x5C) ? KeyModifiers.Win : 0);
}
