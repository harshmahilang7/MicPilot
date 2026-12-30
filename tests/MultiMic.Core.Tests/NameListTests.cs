using MultiMic.Core;

namespace MultiMic.Core.Tests;

public class NameListTests
{
    [Fact]
    public void A_name_counts_once_it_was_heard_twice()
    {
        var names = new NameList();
        Assert.True(names.Add("Arjun, Rahul"));
        Assert.Empty(names.Top(10));
        names.Add("arjun"); // not written like a name
        Assert.Empty(names.Top(10));
        names.Add("Arjun, Arjun");
        Assert.Equal(["Arjun"], names.Top(10));
    }

    [Fact]
    public void Anything_else_is_ignored()
    {
        var names = new NameList();
        Assert.False(names.Add("NONE"));
        Assert.False(names.Add("There are no names in this long sentence, ab"));
        Assert.True(new NameList().Add("अर्जुन, दिल्ली")); // the model answers in either script
        for (int i = 0; i < 500; i++) names.Add("Name" + i);
        Assert.Equal(300, names.All.Count);
    }
}
