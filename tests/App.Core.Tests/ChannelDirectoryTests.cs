using Irc.Client;

namespace App.Core.Tests;

public class ChannelDirectoryTests
{
    private static readonly ListedChannel[] Channels =
        [new("#linux", 40, "Hilfe und Plausch"), new("#Anime", 40, "Serien"), new("#kaffee", 3, "Linux ohne Zucker"), new("#leer", 1, "")];

    [Theory]
    [InlineData("", 0, ChannelOrder.MostUsers, "#Anime #linux #kaffee #leer")]
    [InlineData("", 0, ChannelOrder.FewestUsers, "#leer #kaffee #Anime #linux")]
    [InlineData("", 0, ChannelOrder.NameDescending, "#linux #leer #kaffee #Anime")]
    [InlineData("LINUX", 0, ChannelOrder.NameAscending, "#kaffee #linux")]
    [InlineData(" linux  zucker ", 0, ChannelOrder.MostUsers, "#kaffee")]
    [InlineData("linux", 10, ChannelOrder.MostUsers, "#linux")]
    [InlineData("gibtsnicht", 0, ChannelOrder.MostUsers, "")]
    public void Filter(string text, int minimum, ChannelOrder order, string expected) =>
        Assert.Equal(expected, string.Join(' ', ChannelDirectory.Filter(Channels, text, minimum, order).Select(c => c.Name)));

    [Theory]
    [InlineData("[+nt] Willkommen", "Willkommen")]
    [InlineData("[+ntl 50] \u000304Rot\u000f", "Rot")]
    [InlineData("[Neu] Willkommen", "[Neu] Willkommen")]
    public void Topic(string raw, string expected) => Assert.Equal(expected, ChannelDirectory.Clean(raw));
}
