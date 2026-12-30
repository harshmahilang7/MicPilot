using MultiMic.Core;

namespace MultiMic.Core.Tests;

public class NotePeopleTests
{
    private const string Notes = "* Person 1 sends it to Person 12.\n\n**15:11 Me:** a\n\n**15:11 Person 1:** b\n\n**15:12 Person 12:** Person 1, hello";

    [Fact]
    public void Finds_everyone_but_me() => Assert.Equal(["Person 1", "Person 12"], NotePeople.In(Notes));

    [Fact]
    public void Puts_a_name_in_everywhere() =>
        Assert.Equal("* Meera sends it to Person 12.\n\n**15:11 Me:** a\n\n**15:11 Meera:** b\n\n**15:12 Person 12:** Meera, hello", NotePeople.Rename(Notes, [("Person 1", "Meera")]));

    [Fact]
    public void Two_people_can_swap() =>
        Assert.Equal(["Person 12", "Person 1"], NotePeople.In(NotePeople.Rename(Notes, [("Person 1", "Person 12"), ("Person 12", "Person 1")])));

    [Fact]
    public void Old_notes_say_others() => Assert.Equal("**15:11 Rahul:** the others", NotePeople.Rename("**15:11 Others:** the others", [("Others", "Rahul")]));
}
