namespace App.Core.Tests;

public class HighlightTests
{
    [Theory]
    [InlineData("max: hallo", true)]
    [InlineData("hallo Max!", true)]
    [InlineData("max", true)]
    [InlineData("das maximale", false)]
    [InlineData("max_ ist jemand anders", false)]
    [InlineData("das Release kommt", true)]
    [InlineData("Ticket 1234", true)]
    [InlineData("Ticket abc", false)]
    public void Matches(string text, bool expected) =>
        Assert.Equal(expected, new HighlightMatcher("max", ["release", @"/ticket \d+/", "/kaputt(/", " "]).IsMatch(text));

    [Fact]
    public void NickWithSpecialCharacters() => Assert.True(new HighlightMatcher("[m]a|x", []).IsMatch("hi [M]a|x, na?"));

    [Fact]
    public void InvalidExpressions_AreReported()
    {
        Assert.False(HighlightMatcher.IsValid("/(/"));
        Assert.True(HighlightMatcher.IsValid("/a+/"));
    }

    [Fact]
    public void Formatting_IsStripped() => Assert.Equal("rot fett 1", PlainText.Strip("\u000304,01rot\u0003 \u0002fett\u000f 1"));
}
