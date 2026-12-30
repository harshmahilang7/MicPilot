using MultiMic.Core;

namespace MultiMic.Core.Tests;

public class HesitationTests
{
    [Theory]
    [InlineData("I think we should", true)]
    [InlineData("Can you please send me the", true)]
    [InlineData("Um.", true)]
    [InlineData("So we...", true)]
    [InlineData("I will finish it by tomorrow.", false)]
    [InlineData("Okay?", false)]
    [InlineData("अर्जुन को बोलो कल मीटिंग है", false)]
    [InlineData("", false)]
    public void Tells_unfinished_sentences(string heard, bool unfinished) => Assert.Equal(unfinished, Hesitation.Unfinished(heard));

    [Fact]
    public void Sounds_are_not_words()
    {
        Assert.True(Hesitation.OnlySounds("Um, uh..."));
        Assert.False(Hesitation.OnlySounds("Um, yes."));
        Assert.False(Hesitation.OnlySounds(""));
    }
}
