using MultiMic.Core;

namespace MultiMic.Core.Tests;

public class LearnedTests
{
    [Fact]
    public void The_same_mistake_is_not_made_twice()
    {
        var learned = new Learned();
        learned.Add("रॉने फाइल भेजी क्या", "राहुल ने फ़ाइल भेजी क्या?");
        Assert.Equal("राहुल ने फ़ाइल भेजी क्या?", learned.Correct("रॉने फाइल भेजी क्या?"));
        Assert.Equal("मैं घर जा रहा हूँ", learned.Correct("मैं घर जा रहा हूँ"));
        Assert.Single(learned.Like("रॉने फाइल भेज दी क्या"));
        Assert.Empty(learned.Like("मुझे अभी समय नहीं है"));
    }

    [Fact]
    public void One_word_is_only_a_hint_and_right_words_are_no_mistake()
    {
        var learned = new Learned([new("बात", "बाद")]);
        Assert.Equal("बात", learned.Correct("बात"));
        learned.Add("हां मैं आता हूं", "हाँ, मैं आता हूँ।");
        Assert.Single(learned.All);
        learned.Add("एक दो तीन", "एक दो चार");
        learned.Add("एक दो तीन", "एक दो तीन");
        Assert.Single(learned.All); // taken back
    }

    [Fact]
    public void Spelling_variants_are_the_same() => Assert.Equal(Learned.Plain("हाँ, फ़ाइल!"), Learned.Plain("हां फाइल"));
}
