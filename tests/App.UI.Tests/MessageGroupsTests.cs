using App.UI.Chat;
using Irc.Storage;

namespace App.UI.Tests;

public class MessageGroupsTests
{
    private static readonly DateTime Start = new(2026, 12, 27, 18, 0, 0, DateTimeKind.Utc);

    private static ChatMessage Line(string nick, MessageKind kind = MessageKind.Message, string? replyTo = null, string? quoted = null, int minutes = 0) =>
        new(0, Start.AddMinutes(minutes), kind, nick, "text") { ReplyTo = replyTo, ReplyNick = quoted is null ? null : "max", ReplyText = quoted };

    [Fact]
    public void LongServiceOutput_IsOneBlock()
    {
        var line = Line("ChanServ", MessageKind.Notice, "befehl");
        Assert.True(MessageGroups.StartsGroup(null, line));
        Assert.False(MessageGroups.ShowsReply(null, line)); // den Befehl kennen wir nicht
        Assert.False(MessageGroups.StartsGroup(line, line));
    }

    [Fact]
    public void KnownCommand_IsQuotedOnce()
    {
        var line = Line("ChanServ", MessageKind.Notice, "befehl", "help");
        Assert.True(MessageGroups.ShowsReply(Line("max"), line));
        Assert.False(MessageGroups.ShowsReply(line, line));
        Assert.False(MessageGroups.StartsGroup(line, line));
    }

    [Fact]
    public void RepliesOfPeople_StaySeparate()
    {
        var first = Line("anna", replyTo: "a", quoted: "Frage");
        Assert.True(MessageGroups.ShowsReply(Line("anna"), first));
        Assert.True(MessageGroups.StartsGroup(Line("anna"), first));
        Assert.True(MessageGroups.StartsGroup(first, Line("anna", replyTo: "b", quoted: "Andere Frage")));
        Assert.True(MessageGroups.ShowsReply(Line("bert", replyTo: "a", quoted: "Frage"), first));
        // Auch eine nicht geladene Nachricht soll man erkennen.
        Assert.True(MessageGroups.ShowsReply(null, Line("anna", replyTo: "alt")));
    }

    [Fact]
    public void OtherPersonKindOrLaterTime_StartsGroup()
    {
        var line = Line("anna");
        Assert.False(MessageGroups.StartsGroup(line, line));
        Assert.True(MessageGroups.StartsGroup(line, Line("bert")));
        Assert.True(MessageGroups.StartsGroup(line, Line("anna", MessageKind.Action)));
        Assert.True(MessageGroups.StartsGroup(line, Line("anna", minutes: 6)));
        Assert.True(MessageGroups.StartsGroup(Line("anna", MessageKind.Join), Line("anna", MessageKind.Join)));
    }
}
