using MultiMic.Core;

namespace MultiMic.Core.Tests;

public class MicMuteKeeperTests
{
    private static readonly string[] Both = ["desk", "headset"];

    [Fact]
    public void Mutes_only_mics_other_apps_use_and_gives_them_back()
    {
        var k = new MicMuteKeeper([]);
        Assert.Equal(new Dictionary<string, bool> { ["desk"] = true }, k.Update(true, [new("desk", false)], Both));
        Assert.Empty(k.Update(true, [new("desk", true)], Both));
        Assert.Equal(new Dictionary<string, bool> { ["desk"] = false }, k.Update(false, [new("desk", true)], Both));
        Assert.Empty(k.Held);
    }

    [Fact]
    public void An_app_that_closed_while_muted_does_not_leave_the_mic_dead()
    {
        var k = new MicMuteKeeper([]);
        k.Update(true, [new("desk", false)], Both);
        Assert.False(k.Update(false, [], Both)["desk"]);
    }

    [Fact]
    public void A_mic_muted_by_its_own_button_stays_muted()
    {
        var k = new MicMuteKeeper([]);
        Assert.Empty(k.Update(true, [new("headset", true)], Both));
        Assert.Empty(k.Update(false, [new("headset", true)], Both));
    }

    [Fact]
    public void An_unplugged_or_crashed_mic_is_given_back_later()
    {
        var k = new MicMuteKeeper(["headset"]);
        Assert.Empty(k.Update(false, [], ["desk"]));
        Assert.Single(k.Held);
        Assert.False(k.Update(false, [], Both)["headset"]);
        Assert.Empty(k.Held);
    }
}
