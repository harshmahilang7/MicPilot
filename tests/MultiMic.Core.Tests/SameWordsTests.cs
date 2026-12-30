using MultiMic.Core;

namespace MultiMic.Core.Tests;

public class SameWordsTests
{
    [Theory]
    [InlineData("Yes.", "yes", 1)]
    [InlineData("Okay.", "OK", 1)]
    [InlineData("I will send you the file.", "I'll send you the file", 0.6)]
    [InlineData("Yes.", "mic cutting wala ye wala cheez yes", 0)]
    [InlineData("No.", "", 0)]
    public void Counts_missing_wrong_and_extra_words(string wanted, string heard, double score) => Assert.Equal(score, SameWords.Score(wanted, heard), 0.1);
}
