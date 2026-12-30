using System.Text.Json;
using MultiMic.Core;

namespace MultiMic.Core.Tests;

public class ProfileTests
{
    private static readonly Settings Usual = new() { Translate = false, NoiseOn = true, VolumePercent = 80 };

    [Fact]
    public void An_app_gets_its_own_settings_and_the_rest_stays()
    {
        Settings saved = Usual.Remember((Usual with { Translate = true, Mode = TalkMode.PushToTalk }).ToProfile("Discord"));
        Settings used = saved.With(saved.ProfileOf("discord")!);
        Assert.True(used.Translate);
        Assert.Equal(TalkMode.PushToTalk, used.Mode);
        Assert.Equal(80, used.VolumePercent);
        Assert.False(saved.Translate);
    }

    [Fact]
    public void A_change_while_the_app_is_used_is_kept_for_that_app_only()
    {
        Settings saved = Usual.Remember(Usual.ToProfile("Discord"));
        Settings used = saved.With(saved.ProfileOf("Discord")!) with { NoiseOn = false, VolumePercent = 50 };
        Settings stored = used.Unmix(saved, "Discord");
        Assert.True(stored.NoiseOn);
        Assert.False(stored.ProfileOf("Discord")!.NoiseOn);
        Assert.Equal(50, stored.VolumePercent); // volume is not part of a profile
        Assert.Single(stored.Profiles);
    }

    [Fact]
    public void Forgetting_and_older_files_work()
    {
        Assert.Empty(Usual.Remember(Usual.ToProfile("Zoom")).Forget("zoom").Profiles);
        Settings old = JsonSerializer.Deserialize<Settings>("""{"VolumePercent":70}""", Wire.Indented)!;
        Assert.Empty(old.Profiles);
        Assert.Empty(old.IgnoredMics);
        Settings again = JsonSerializer.Deserialize<Settings>(JsonSerializer.Serialize(Usual.Remember(Usual.ToProfile("Zoom")), Wire.Indented), Wire.Indented)!;
        Assert.Equal("Zoom", Assert.Single(again.Profiles).App);
    }
}
