namespace App.Core.Tests;

public class ServiceReplyTests
{
    private static DateTime Utc(int year, int month, int day, int hour, int minute, int second) => new(year, month, day, hour, minute, second, DateTimeKind.Utc);

    [Fact]
    public void Anope_Channel()
    {
        var reply = ServiceReply.Parse("ChanServ",
        [
            "Information for channel \u0002#raum\u0002:", "     Founder: anna", " Description: Treffpunkt: für alle",
            "  Registered: Dec 27 19:04:42 2009 UTC (17 years ago)", "   Last used: Dec 27 19:04:47 2026 UTC (now)", "   Mode lock: +nt", "Topic set by: anna",
        ]);
        Assert.Equal(("anna", "Treffpunkt: für alle", Utc(2009, 12, 27, 19, 4, 42), Utc(2026, 12, 27, 19, 4, 47), false),
            (reply.Founder, reply.Description, reply.Registered, reply.LastUsed, reply.NotRegistered));
        Assert.Equal("Information for channel #raum:", reply.Lines[0]);
    }

    [Fact]
    public void Ergo_Account()
    {
        // Die Zeilen über Channels dürfen nicht als Datum gelten.
        var reply = ServiceReply.Parse("NickServ",
            ["Account: anna", "Registered at: Sun, 27 Dec 2026 19:03:37 UTC", "Account anna has 1 registered channel(s).", "Registered channel: #raum"]);
        Assert.Equal(Utc(2026, 12, 27, 19, 3, 37), reply.Registered);
        Assert.False(reply.NotRegistered);
    }

    [Theory]
    [InlineData("Nick \u0002nix\u0002 isn't registered.")]
    [InlineData("That nickname is not registered")]
    [InlineData("Channel #nix is not registered")]
    [InlineData("Der Nick nix ist nicht registriert.")]
    public void Unregistered_InAnyWording(string line) => Assert.True(ServiceReply.Parse("NickServ", [line]).NotRegistered);

    [Theory]
    [InlineData("Jul 22 10:04:31 2012 +0000 (14y 23w 1d ago)", "2012-07-22 10:04:31")]
    [InlineData("Jul 22 10:04:31 2012 +0200", "2012-07-22 08:04:31")]
    [InlineData("Sun 22 Jul 2012 10:04:31 CEST", "2012-07-22 10:04:31")]
    [InlineData("22. Mär 2012 10:04", "2012-03-22 10:04:00")]
    [InlineData("22.07.2012 10:04:31", "2012-07-22 10:04:31")]
    [InlineData("2012-07-22 10:04:31Z", "2012-07-22 10:04:31")]
    [InlineData("now", null)]
    [InlineData("(about 3 weeks ago)", null)]
    [InlineData("Feb 31 10:04:31 2012 UTC", null)]
    public void Dates(string text, string? expected) =>
        Assert.Equal(expected, ServiceReply.ParseDate(text)?.ToString("yyyy-MM-dd HH:mm:ss"));
}
