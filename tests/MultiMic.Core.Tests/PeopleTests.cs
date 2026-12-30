using MultiMic.Core;

namespace MultiMic.Core.Tests;

public class PeopleTests
{
    // Two voices at right angles; the third number is what differs from sentence to sentence.
    private static float[] Voice(float a, float b, float c) { float n = MathF.Sqrt(a * a + b * b + c * c); return [a / n, b / n, c / n]; }

    [Fact]
    public void Numbers_people_in_the_order_they_speak()
    {
        var p = new People();
        Assert.Equal([1, 2, 1, 2], p.Tell([(2, Voice(1, 0, .3f)), (9, Voice(0, 1, .2f)), (4, Voice(1, .1f, 0)), (3, Voice(.1f, 1, 0))]));
    }

    [Fact]
    public void Knows_them_again_later_in_the_meeting()
    {
        var p = new People();
        p.Tell([(5, Voice(1, 0, 0)), (5, Voice(0, 1, 0))]);
        Assert.Equal([2, 3, 1], p.Tell([(5, Voice(.1f, 1, 0)), (5, Voice(0, 0, 1)), (5, Voice(1, .1f, 0))]));
    }

    [Fact]
    public void Keeps_the_numbers_over_a_restart()
    {
        var p = new People();
        p.Tell([(5, Voice(1, 0, 0)), (5, Voice(0, 1, 0))]);
        Assert.Equal([2, 1, 3], new People(p.Voices).Tell([(5, Voice(0, 1, .2f)), (5, Voice(1, 0, .2f)), (5, Voice(0, 0, 1))]));
    }

    [Fact]
    public void A_short_word_does_not_make_a_new_person()
    {
        var p = new People();
        Assert.Equal([1, 1, 1], p.Tell([(5, Voice(1, 0, 0)), (.8, Voice(0, 1, 0)), (.5, null)]));
        Assert.Equal(1, p.Count);
    }
}
