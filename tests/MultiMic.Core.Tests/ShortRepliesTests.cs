using MultiMic.Core;

namespace MultiMic.Core.Tests;

public class ShortRepliesTests
{
    [Theory]
    [InlineData("हाँ।", "Yes.")]
    [InlineData("Haan", "Yes.")]
    [InlineData("जी हां!", "Yes.")]
    [InlineData("नहीं, नहीं", "No, no.")]
    [InlineData("ठीक है", "Okay.")]
    [InlineData("theek hai.", "Okay.")]
    public void Short_answers_are_always_translated_the_same(string heard, string english) => Assert.Equal(english, ShortReplies.Translate(heard));

    [Theory]
    [InlineData("हाँ मैं कल आऊंगा")]
    [InlineData("")]
    public void Anything_longer_is_left_to_the_model(string heard) => Assert.Null(ShortReplies.Translate(heard));
}
