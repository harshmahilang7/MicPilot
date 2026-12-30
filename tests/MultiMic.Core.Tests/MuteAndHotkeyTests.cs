using MultiMic.Core;

namespace MultiMic.Core.Tests;

public class MuteAndHotkeyTests
{
    [Fact]
    public void Push_to_talk_stays_open_for_the_release_delay()
    {
        var m = new MuteController { Mode = TalkMode.PushToTalk };
        Assert.False(m.Update(10));
        m.SetTalkKey(true);
        Assert.True(m.Update(10));
        m.SetTalkKey(false);
        int open = 0;
        while (m.Update(10)) open++;
        Assert.Equal(20, open);
    }

    [Fact]
    public void Global_mute_wins_over_push_to_talk()
    {
        var m = new MuteController { Mode = TalkMode.PushToTalk, Muted = true };
        m.SetTalkKey(true);
        Assert.False(m.Update(10));
    }

    [Theory]
    [InlineData("Ctrl+Alt+M", KeyModifiers.Ctrl | KeyModifiers.Alt, 'M')]
    [InlineData("xbutton2", KeyModifiers.None, 6)]
    [InlineData("Shift+F13", KeyModifiers.Shift, 0x7C)]
    [InlineData("Num0", KeyModifiers.None, 0x60)]
    public void Hotkeys_parse(string text, KeyModifiers modifiers, int key)
    {
        Assert.True(Hotkey.TryParse(text, out Hotkey h));
        Assert.Equal(new Hotkey(modifiers, key), h);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Ctrl+")]
    [InlineData("Banana+M")]
    [InlineData("F25")]
    public void Bad_hotkeys_are_rejected(string text) => Assert.False(Hotkey.TryParse(text, out _));

    private static (HotkeyTracker, List<string>) Tracker(string toggle, string talk)
    {
        Hotkey.TryParse(toggle, out Hotkey a);
        Hotkey.TryParse(talk, out Hotkey b);
        var t = new HotkeyTracker { Toggle = a, Talk = b };
        var log = new List<string>();
        t.TogglePressed += () => log.Add("toggle");
        t.TalkChanged += d => log.Add(d ? "down" : "up");
        return (t, log);
    }

    [Fact]
    public void One_key_does_both_and_another_changes_the_mode()
    {
        var (t, log) = Tracker("F3", "F3");
        t.Mode = new Hotkey(KeyModifiers.Ctrl | KeyModifiers.Alt, 'T');
        t.ModePressed += () => log.Add("mode");
        t.OnKey(0x72, true); t.OnKey(0x72, true); t.OnKey(0x72, false);
        Assert.Equal(["toggle", "down", "up"], log); // the engine uses the one that belongs to the mode
        foreach (int key in new[] { 0x11, 0x12, 'T' }) t.OnKey(key, true);
        Assert.Equal("mode", log[^1]);
    }

    [Fact]
    public void The_camera_key_does_not_mute()
    {
        var (t, log) = Tracker("Ctrl+Alt+M", "XButton1");
        t.Camera = new Hotkey(KeyModifiers.Ctrl | KeyModifiers.Alt, 'K');
        t.CameraPressed += () => log.Add("camera");
        foreach (int key in new[] { 0x11, 0x12, 'K', 'K' }) t.OnKey(key, true);
        Assert.Equal(["camera"], log);
    }

    [Fact]
    public void Toggle_fires_once_per_press_with_exact_modifiers()
    {
        var (t, log) = Tracker("Ctrl+Alt+M", "XButton1");
        t.OnKey('M', true); t.OnKey('M', false);
        t.OnKey(0x11, true); t.OnKey(0x12, true);
        t.OnKey('M', true); t.OnKey('M', true); t.OnKey('M', false);
        Assert.Equal(["toggle"], log);
    }

    [Fact]
    public void Talk_works_with_extra_modifiers_and_recovers_from_a_lost_release()
    {
        var (t, log) = Tracker("Ctrl+Alt+M", "XButton1");
        t.OnKey(0x10, true);
        t.OnKey(5, true);
        t.ReleaseStale(_ => false);
        Assert.Equal(["down", "up"], log);
    }

    [Fact]
    public void Settings_round_trip_and_survive_a_damaged_file()
    {
        string path = Path.Combine(Path.GetTempPath(), $"multimic-{Guid.NewGuid():N}.json");
        try
        {
            new Settings { Mode = TalkMode.PushToTalk, VolumePercent = 70 }.Save(path);
            Assert.Equivalent(new Settings { Mode = TalkMode.PushToTalk, VolumePercent = 70 }, Settings.Load(path));
            File.WriteAllText(path, "{ broken");
            Assert.Equivalent(new Settings(), Settings.Load(path));
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData("Ctrl+Alt+M")]
    [InlineData("XButton2")]
    [InlineData("Shift+F13")]
    [InlineData("Num0")]
    [InlineData("Ctrl")]
    [InlineData("Ctrl+Alt+Shift+Win+PageUp")]
    public void Hotkeys_are_written_the_way_they_are_read(string text)
    {
        Assert.True(Hotkey.TryParse(text, out Hotkey h));
        Assert.Equal(text, h.ToString());
    }

    [Theory]
    [InlineData("M", true)]
    [InlineData("Shift+M", true)]
    [InlineData("Space", true)]
    [InlineData("Shift", true)]
    [InlineData("Ctrl+M", false)]
    [InlineData("F8", false)]
    [InlineData("XButton1", false)]
    public void Keys_used_for_writing_are_known(string text, bool typing)
    {
        Hotkey.TryParse(text, out Hotkey h);
        Assert.Equal(typing, h.IsTypingKey);
    }

    [Fact]
    public void Unsupported_key_has_no_text() => Assert.Equal("", new Hotkey(KeyModifiers.Ctrl, 0xE7).ToString());
}
