using MultiMic.Core;

namespace MultiMic.Core.Tests;

public class CameraModeTests
{
    private static readonly CameraMode[] Owl = [new(3840, 2160, 30), new(2560, 1440, 30), new(1920, 1080, 60), new(1920, 1080, 30), new(1920, 1080, 20), new(1600, 1200, 30), new(1280, 720, 30), new(640, 480, 30)];

    [Fact]
    public void Offers_wide_sizes_only() => Assert.Equal(["4K", "1440p", "1080p", "720p"], CameraMode.Sizes(Owl).Select(m => m.Name));

    [Fact]
    public void Offers_the_speeds_of_that_size()
    {
        Assert.Equal([30], CameraMode.Rates(Owl, 3840, 2160));
        Assert.Equal([30, 60], CameraMode.Rates(Owl, 1920, 1080));
        Assert.Equal([30, 60], CameraMode.Rates(Owl, 0, 0));
    }

    [Theory]
    [InlineData("0 0 60", true)]
    [InlineData("3840 2160 30", true)]
    [InlineData("#2844009676", false)]
    [InlineData("9000 2160 30", false)]
    [InlineData("a b c", false)]
    [InlineData(null, false)]
    public void Reads_only_what_is_sound(string? text, bool good) => Assert.Equal(good, CameraMode.Parse(text) is not null);
}
