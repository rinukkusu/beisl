using App.UI.Chat;

namespace App.UI.Tests;

public class IrcFormatTests
{
    [Fact]
    public void Styles_ToggleAndReset() => Assert.Equal(
        [new("a"), new("b", TextStyle.Bold), new("c", TextStyle.Bold | TextStyle.Italic), new("d")],
        IrcFormat.Parse("a\x02" + "b\x1D" + "c\x0F" + "d"));

    [Theory]
    [InlineData("\x03" + "04rot\x03 normal", 4, "rot", " normal")]
    [InlineData("\x03" + "4,1rot\x03 normal", 4, "rot", " normal")]
    [InlineData("\x03" + "0412\x03,5", 4, "12", ",5")]
    public void Colors_AreParsed(string text, int color, string colored, string rest) => Assert.Equal(
        [new(colored, Color: color), new(rest)], IrcFormat.Parse(text));

    [Theory]
    [InlineData("\x03")]
    [InlineData("\x04")]
    [InlineData("\x03" + "99")]
    [InlineData("")]
    public void CodesWithoutText_GiveNothing(string text) => Assert.Empty(IrcFormat.Parse(text));

    [Theory]
    [InlineData("siehe https://example.org/a_(b).", "https://example.org/a_(b)")]
    [InlineData("(https://example.org/x)", "https://example.org/x")]
    [InlineData("https://example.org/?q=1, danke", "https://example.org/?q=1")]
    public void Links_AreFoundWithoutTrailingPunctuation(string text, string url)
    {
        var spans = IrcFormat.Parse(text);
        Assert.Equal(url, Assert.Single(spans, s => s.Url is not null).Url);
        Assert.Equal(text, string.Concat(spans.Select(s => s.Text)));
    }

    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData("file:///c:/x")]
    public void OtherSchemes_AreNotLinked(string text) => Assert.All(IrcFormat.Parse(text), s => Assert.Null(s.Url));
}
