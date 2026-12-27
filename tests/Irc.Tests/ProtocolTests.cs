using System.Text;
using Irc.Protocol;

namespace Irc.Tests;

public class ProtocolTests
{
    private static IrcMessage Parse(string line)
    {
        Assert.True(IrcMessage.TryParse(line, out var message));
        return message;
    }

    [Fact]
    public void Message_WithTagsAndSource()
    {
        var m = Parse(@"@time=2026-01-02T03:04:05.678Z;+draft/reply=a\:b\sc\\d;empty :nick!user@host PRIVMSG #chan :hallo  welt :)");
        Assert.Equal("a;b c\\d", m.Tag("+draft/reply"));
        Assert.Equal("", m.Tag("empty"));
        Assert.Null(m.Tag("fehlt"));
        Assert.Equal(new IrcSource("nick", "user", "host"), m.Source);
        Assert.Equal(["#chan", "hallo  welt :)"], m.Parameters);
    }

    [Theory]
    [InlineData(":srv 005 me  A=1   B :are supported\r\n", "005", new[] { "me", "A=1", "B", "are supported" })]
    [InlineData("ping", "PING", new string[0])]
    [InlineData("TOPIC #a :", "TOPIC", new[] { "#a", "" })]
    public void Message_Edges(string line, string command, string[] parameters)
    {
        var m = Parse(line);
        Assert.Equal(command, m.Command);
        Assert.Equal(parameters, m.Parameters);
    }

    [Theory]
    [InlineData("")]
    [InlineData("\r\n")]
    [InlineData(":nur.quelle")]
    [InlineData("@tag=1")]
    public void Message_WithoutCommand_IsRejected(string line) => Assert.False(IrcMessage.TryParse(line, out _));

    [Theory]
    [InlineData("PRIVMSG #a :b c")]
    [InlineData("PRIVMSG #a ::)")]
    [InlineData("TOPIC #a :")]
    [InlineData(@"@+draft/reply=x\:y\sz TAGMSG #a")]
    public void Message_RoundTrips(string line) => Assert.Equal(line, Parse(line).ToString());

    [Fact]
    public void Message_CannotSmuggleSecondLine()
    {
        Assert.Throws<FormatException>(() => new IrcMessage("PRIVMSG", "#a", "x\r\nQUIT").ToString());
        Assert.Throws<FormatException>(() => new IrcMessage("PRIVMSG", "a b", "x").ToString());
    }

    [Fact]
    public void Features_AreRead()
    {
        var f = new ServerFeatures();
        f.Apply(Parse(@":s 005 me NETWORK=Mein\x20Netz PREFIX=(qaohv)~&@%+ CHANMODES=b,k,l,imnpst CHATHISTORY=50 CASEMAPPING=rfc1459 :are supported"));
        Assert.Equal(("Mein Netz", "~&@%+", 50), (f.Network, f.PrefixSymbols, f.HistoryLimit));
        Assert.True(f.Names.Equals("Nick[a]", "nICK{A}"));
        Assert.Equal("#a", f.StripStatus("@#a"));
        Assert.Equal([(true, 'o', "x"), (false, 'l', null), (true, 'k', "key"), (true, 'm', null), (false, 'b', "*!*@*")],
            f.ParseModes(["+o-l+km-b", "x", "key", "*!*@*"]));
        f.Apply(Parse(":s 005 me CASEMAPPING=ascii :are supported"));
        Assert.False(f.Names.Equals("a[", "a{"));
    }

    [Fact]
    public void Scram_MatchesRfc7677()
    {
        var scram = new SaslScramSha256("user", "pencil", "rOprNGfwEbeRWgbNEkqO");
        string Step(string text) => Encoding.UTF8.GetString(scram.Respond(Encoding.UTF8.GetBytes(text)));
        Assert.Equal("n,,n=user,r=rOprNGfwEbeRWgbNEkqO", Step(""));
        Assert.Equal("c=biws,r=rOprNGfwEbeRWgbNEkqO%hvYDpWUa2RaTCAfuxFIlj)hNlF$k0,p=dHzbZapWIk4jUhN+Ute9ytag9zjfMHgsqmmiz7AndVQ=",
            Step("r=rOprNGfwEbeRWgbNEkqO%hvYDpWUa2RaTCAfuxFIlj)hNlF$k0,s=W22ZaJ0SNY7soEsUEjb6gQ==,i=4096"));
        Assert.False(scram.IsComplete);
        Step("v=6rriTRBi23WpRR/wtup+mMhUZUn/dB5nLTJRsjl95G4=");
        Assert.True(scram.IsComplete);
    }

    [Fact]
    public void Scram_RejectsWrongServer()
    {
        var scram = new SaslScramSha256("user", "pencil", "abc");
        scram.Respond([]);
        Assert.Throws<SaslException>(() => scram.Respond("r=fremd,s=W22ZaJ0SNY7soEsUEjb6gQ==,i=4096"u8.ToArray()));
        scram = new SaslScramSha256("user", "pencil", "abc");
        scram.Respond([]);
        scram.Respond("r=abcdef,s=W22ZaJ0SNY7soEsUEjb6gQ==,i=4096"u8.ToArray());
        Assert.Throws<SaslException>(() => scram.Respond("v=AAAA"u8.ToArray()));
    }

    [Theory]
    [InlineData("kurz", 100)]
    [InlineData("eins zwei drei vier fünf sechs sieben acht", 12)]
    [InlineData("😀👍🏽👩‍👩‍👧😀👍🏽👩‍👩‍👧😀", 30)]
    [InlineData("ohneleerzeichenabersehrlangundnochlänger", 7)]
    public void Splitter_KeepsTextAndLimit(string text, int max)
    {
        var parts = MessageSplitter.Split(text, max).ToList();
        Assert.All(parts, p => Assert.InRange(Encoding.UTF8.GetByteCount(p), 1, max));
        Assert.Equal(text.Replace(" ", ""), string.Concat(parts).Replace(" ", ""));
        Assert.DoesNotContain(parts, p => char.IsLowSurrogate(p[0]) || p[0] == '\u200d');
    }
}
