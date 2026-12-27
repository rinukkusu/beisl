using System.Diagnostics;
using Irc.Storage;

namespace App.Core.Tests;

public sealed class DatabaseTests : IDisposable
{
    private static readonly DateTime Start = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"irc-client-test-{Guid.NewGuid():N}.db");
    private readonly ChatDatabase _db;
    private readonly long _buffer;

    public DatabaseTests()
    {
        _db = new(_path);
        var network = _db.SaveNetwork(new() { Name = "Test", Host = "localhost", Nick = "ich" });
        _buffer = _db.SaveBuffer(new(0, network.Id, BufferKind.Channel, "#test")).Id;
    }

    private static ChatMessage Message(int second, string text, string? msgId = null, string nick = "du") =>
        new(0, Start.AddSeconds(second), MessageKind.Message, nick, text) { MsgId = msgId };

    private IReadOnlyList<string> Texts(int start, int count) =>
        [.. _db.GetRange(_buffer, start, count, _db.CountMessages(_buffer)).Select(m => m.Text)];

    [Fact]
    public void Messages_AreOrderedByTimeFromBothEnds()
    {
        _db.AddMessages(_buffer, [.. Enumerable.Range(0, 20).Select(i => Message(i * 2, $"n{i}"))]);
        _db.AddMessages(_buffer, [Message(5, "dazwischen")], fromHistory: true);
        Assert.Equal(["n1", "n2", "dazwischen", "n3"], Texts(1, 4));
        Assert.Equal(["n17", "n18", "n19"], Texts(18, 3));
        Assert.Equal(["n18", "n19"], Texts(19, 10)); // mehr verlangt als vorhanden
        var middle = _db.GetRange(_buffer, 3, 1, 21)[0];
        Assert.Equal(3, _db.IndexOf(_buffer, middle.Id));
        Assert.Equal(-1, _db.IndexOf(_buffer, 999));
    }

    [Fact]
    public void Duplicates_AreSkipped()
    {
        Assert.Equal(2, _db.AddMessages(_buffer, [Message(1, "a", "id1"), Message(2, "b")]).Count);
        Assert.Equal("c", Assert.Single(_db.AddMessages(_buffer, [Message(1, "a", "id1"), Message(2, "b"), Message(3, "c")], fromHistory: true)).Text);
        // Live darf jemand zweimal dasselbe schreiben.
        Assert.Single(_db.AddMessages(_buffer, [Message(2, "b")]));
    }

    [Fact]
    public void Replies_AndReactions_AreAttached()
    {
        _db.AddMessages(_buffer, [Message(1, "Frage", "q"), Message(2, "Antwort", "a") with { ReplyTo = "q" }, Message(3, "x") with { ReplyTo = "fehlt" }]);
        Assert.True(_db.SetReaction(_buffer, "q", "👍", "anna", true));
        Assert.False(_db.SetReaction(_buffer, "q", "👍", "anna", true));
        _db.SetReaction(_buffer, "q", "👍", "bert", true);
        _db.SetReaction(_buffer, "q", "🎉", "bert", true);
        _db.SetReaction(_buffer, "q", "🎉", "bert", false);
        var messages = _db.GetRange(_buffer, 0, 3, 3);
        Assert.Equal(["anna", "bert"], Assert.Single(messages[0].Reactions).Nicks);
        Assert.Equal(("du", "Frage"), (messages[1].ReplyNick, messages[1].ReplyText));
        Assert.Null(messages[2].ReplyText);
        Assert.True(messages[0].SameAs(_db.GetRange(_buffer, 0, 1, 3)[0]));

        // Neue Reaktionen kommen hinten dazu, sonst springen die Knöpfe unter der Maus weg.
        foreach (var emoji in new[] { "🐧", "❤️" }) _db.SetReaction(_buffer, "q", emoji, "anna", true);
        Assert.Equal(["👍", "🐧", "❤️"], _db.GetRange(_buffer, 0, 1, 3)[0].Reactions.Select(r => r.Emoji));
    }

    [Fact]
    public void Unread_CountsOnlyTextFromOthers()
    {
        _db.AddMessages(_buffer, [Message(1, "alt"), Message(5, "neu") with { Highlight = true }, Message(6, "ich") with { Own = true },
            Message(7, "") with { Kind = MessageKind.Join }, Message(8, "auch neu")]);
        var (first, count, highlights) = _db.GetUnread(_buffer, Start.AddSeconds(1));
        Assert.Equal((2, 1), (count, highlights));
        Assert.Equal(1, _db.IndexOf(_buffer, first!.Value));
        Assert.Null(_db.GetUnread(_buffer, Start.AddSeconds(8)).FirstId);
    }

    [Theory]
    [InlineData("syst", new[] { "systemd läuft" })]
    [InlineData("LAUFT", new[] { "systemd läuft" })]
    [InlineData("c++ \"kaputt", new[] { "c++ ist nicht \"kaputt\"" })]
    [InlineData("AND OR", new string[0])]
    [InlineData("***", new string[0])]
    public void Search_IsForgivingAndSafe(string query, string[] expected)
    {
        _db.AddMessages(_buffer, [Message(1, "systemd läuft"), Message(2, "c++ ist nicht \"kaputt\""), Message(3, "systemd") with { Kind = MessageKind.Topic }]);
        Assert.Equal(expected, _db.Search(query).Select(h => h.Message.Text));
    }

    [Fact]
    public void Search_FiltersByNickAndBuffer()
    {
        _db.AddMessages(_buffer, [Message(1, "hallo", nick: "Anna"), Message(2, "hallo", nick: "bert")]);
        Assert.Equal("Anna", Assert.Single(_db.Search("hallo", nick: "anna")).Message.Nick);
        Assert.Single(_db.Search("", nick: "bert", bufferId: _buffer));
        Assert.Empty(_db.Search("hallo", bufferId: _buffer + 1));
    }

    [Fact]
    public void DeletingNetwork_RemovesEverything()
    {
        _db.AddMessages(_buffer, [Message(1, "weg")]);
        _db.DeleteNetwork(_db.GetNetworks()[0].Id);
        Assert.Empty(_db.GetBuffers());
        Assert.Empty(_db.Search("weg"));
        Assert.Equal(0, _db.CountMessages(_buffer));
    }

    [Fact]
    public void LargeHistory_StaysFast()
    {
        const int total = 200_000;
        _db.AddMessages(_buffer, [.. Enumerable.Range(0, total).Select(i => Message(i, $"nachricht {i} wort{i % 1000}"))]);
        var watch = Stopwatch.StartNew();
        Assert.Equal("nachricht 100000 wort0", Texts(100_000, 150)[0]);
        _db.IndexOf(_buffer, 100_000);
        Assert.Equal(100, _db.Search("wort77").Count);
        Assert.InRange(watch.ElapsedMilliseconds, 0, 500);
    }

    public void Dispose()
    {
        _db.Dispose();
        File.Delete(_path);
    }
}
