using MultiMic.Core;

namespace MultiMic.Core.Tests;

public class ContextTests
{
    [Fact]
    public void Earlier_sentences_come_along_for_a_minute()
    {
        var c = new Context();
        Assert.Equal("फोन की बैटरी खत्म हो गई थी", c.With("फोन की बैटरी खत्म हो गई थी", 0));
        string second = c.With("इसलिए नहीं उठाया", 5000);
        Assert.Contains("बैटरी", second);
        Assert.EndsWith("Translate only this:\nइसलिए नहीं उठाया", second);
        Assert.Equal("दिखाओ मेरे को", c.With("दिखाओ मेरे को", 90_000));
    }

    [Fact]
    public void The_same_sentence_heard_longer_is_not_its_own_context()
    {
        var c = new Context();
        c.With("मुझे लगता है कि", 0);
        Assert.Equal("मुझे लगता है कि कल चलते हैं", c.With("मुझे लगता है कि कल चलते हैं", 800));
    }
}
