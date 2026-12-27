using System.Collections.Concurrent;
using App.Core;
using Irc.Client;
using Irc.Storage;

namespace Irc.IntegrationTests;

internal sealed class MemorySecrets : ISecretStore
{
    private readonly ConcurrentDictionary<string, string> _values = new();
    public string? Get(string key) => _values.GetValueOrDefault(key);
    public void Set(string key, string? secret) { if (secret is null) _values.TryRemove(key, out _); else _values[key] = secret; }
}

/// <summary>Der ganze Client ohne Oberfläche, mit echter Datenbank.</summary>
internal sealed class TestApp : IAsyncDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"irc-client-test-{Guid.NewGuid():N}.db");
    private readonly MemorySecrets _secrets = new();
    private ChatDatabase _database = null!;
    public ConcurrentQueue<ChatNotification> Notifications { get; } = [];
    public ChatService Chat { get; private set; } = null!;

    public TestApp() => Open();

    private void Open()
    {
        _database = new(_path);
        Chat = new(_database, _secrets);
        Chat.NotificationRequested += Notifications.Enqueue;
    }

    public ChatNetwork Add(IrcOptions o, string? password = null, bool connect = true)
    {
        var network = Chat.SaveNetwork(new() { Name = "Test", Host = o.Host, Port = o.Port, Tls = o.Tls, TrustedFingerprint = o.TrustedFingerprint, Nick = o.Nick, SaslUser = o.SaslUser }, password);
        if (connect) Chat.Connect(network);
        return network;
    }

    /// <summary>Beenden und mit derselben Datenbank neu starten.</summary>
    public async Task RestartAsync(Func<Task>? whileOffline = null)
    {
        await Chat.DisposeAsync();
        _database.Dispose();
        if (whileOffline is not null) await whileOffline();
        Open();
        Chat.Start();
    }

    public static async Task<T> UntilAsync<T>(Func<T?> get, string what)
    {
        for (var i = 0; i < 400; i++)
        {
            if (get() is { } value && value is not false) return value;
            await Task.Delay(25);
        }
        throw new TimeoutException(what);
    }

    public Task<ChatBuffer> BufferAsync(string name) =>
        UntilAsync(() => Chat.AllBuffers.FirstOrDefault(b => b.Name == name && b.IsActive), $"Fenster {name}");

    public static async Task<IReadOnlyList<ChatMessage>> AllAsync(ChatBuffer buffer) => await buffer.Log.GetRangeAsync(0, buffer.Log.Count);

    public static Task<ChatMessage> MessageAsync(ChatBuffer buffer, string text) =>
        UntilAsync(() => AllAsync(buffer).Result.FirstOrDefault(m => m.Text == text), $"Nachricht {text}");

    public async ValueTask DisposeAsync()
    {
        await Chat.DisposeAsync();
        _database.Dispose();
        File.Delete(_path);
    }
}

[Collection("Ergo")]
public sealed class ChatServiceTests(ErgoServer server)
{
    private IrcOptions Options(string prefix) =>
        new() { Host = "127.0.0.1", Port = server.PlainPort, Tls = false, Nick = TestClient.Unique(prefix), LinesPerSecond = 1000 };

    [Fact]
    public async Task Infos_ComeFromServerAndServices_NotIntoTheChat()
    {
        var (me, them) = (Options("max"), Options("anna"));
        var name = "#" + TestClient.Unique("raum");
        await using var other = await TestClient.ConnectAsync(them, name);
        other.Session.Send("NS", "REGISTER", "geheim123");
        await other.WaitForAsync<TextReceived>(t => t.Text.Contains("logged in"));
        other.Session.Send("CS", "REGISTER", name);
        await other.WaitForAsync<TextReceived>(t => t.Text.Contains("successfully registered"));
        other.Session.Send("TOPIC", name, "Treffpunkt");
        other.Session.Send("AWAY", "Mittag");
        await using var app = new TestApp();
        var network = app.Add(me);
        await TestApp.UntilAsync(() => network.IsConnected, "Verbindung");
        app.Chat.Submit(network.Server, "/join " + name);
        var buffer = await app.BufferAsync(name);
        await TestApp.UntilAsync(() => buffer.Channel!.Topic == "Treffpunkt", "Thema");
        var session = network.Session!;
        var before = (buffer.Log.Count, network.Server.Log.Count);

        var user = (await session.GetUserInfoAsync(them.Nick.ToUpperInvariant()))!;
        Assert.Equal((true, them.Nick, them.Nick, true, "Mittag"), (user.Online, user.Nick, user.Account, user.Identified, user.Away));
        Assert.Contains(user.Channels, c => c.EndsWith(name));
        Assert.InRange(DateTime.UtcNow - user.OnlineSince!.Value, TimeSpan.FromSeconds(-5), TimeSpan.FromMinutes(5));
        var account = ServiceReply.Parse("NickServ", await session.AskServiceAsync("NickServ", "INFO " + user.Account));
        Assert.InRange(DateTime.UtcNow - account.Registered!.Value, TimeSpan.FromSeconds(-5), TimeSpan.FromMinutes(5));

        var channel = (await session.GetChannelInfoAsync(name))!;
        Assert.Equal(("Treffpunkt", them.Nick), (channel.Topic, channel.TopicBy));
        Assert.Contains('t', channel.Modes);
        Assert.NotNull(channel.Created);
        Assert.NotNull(channel.TopicAt);
        // Zwei Fragen zugleich dürfen sich nicht mischen.
        var replies = await Task.WhenAll(session.AskServiceAsync("ChanServ", "INFO " + name), session.AskServiceAsync("ChanServ", "INFO #gibtsnicht"));
        Assert.Equal(them.Nick, ServiceReply.Parse("ChanServ", replies[0]).Founder);
        Assert.True(ServiceReply.Parse("ChanServ", replies[1]).NotRegistered);

        Assert.False((await session.GetUserInfoAsync("niemand"))!.Online);
        Assert.NotNull(await session.GetChannelInfoAsync("#gibtsnicht"));
        Assert.Equal(before, (buffer.Log.Count, network.Server.Log.Count));
        Assert.DoesNotContain(network.Buffers, b => b.Kind == Irc.Storage.BufferKind.Query);
    }

    [Fact]
    public async Task ChannelList_FindsAndOpensAChannel()
    {
        var name = "#" + TestClient.Unique("raum");
        await using var other = await TestClient.ConnectAsync(Options("anna"), name);
        other.Session.Send("TOPIC", name, "Alles über \u0002Kaffee\u0002");
        await other.WaitForAsync<ActivityReceived>(a => a.Kind == ActivityKind.Topic);
        await using var app = new TestApp();
        var network = app.Add(Options("max"));
        await TestApp.UntilAsync(() => network.IsConnected, "Verbindung");
        var lines = network.Server.Log.Count;

        await network.Directory.LoadAsync(network.Session!);
        Assert.Null(network.Directory.Error);
        Assert.Contains(new ListedChannel(name, 1, "Alles über Kaffee"), network.Directory.Channels);
        Assert.Equal(lines, network.Server.Log.Count);

        app.Chat.OpenChannel(network, name);
        var buffer = await app.BufferAsync(name);
        Assert.Same(buffer, app.Chat.Active);
        app.Chat.Activate(network.Server);
        app.Chat.OpenChannel(network, name.ToUpperInvariant());
        Assert.Same(buffer, app.Chat.Active);
    }

    [Fact]
    public async Task TakenNick_StillNotifiesAndComesBack()
    {
        // Wie nach einem Netzwechsel: Die alte Verbindung hält den Nick noch.
        var me = Options("max");
        var name = "#" + TestClient.Unique("raum");
        var old = await TestClient.ConnectAsync(me, name);
        await using var app = new TestApp();
        var network = app.Add(me);
        await TestApp.UntilAsync(() => network.IsConnected, "Verbindung");
        Assert.Equal(me.Nick + "_", network.Nick);
        app.Chat.Submit(network.Server, "/join " + name);
        await app.BufferAsync(name);
        app.Chat.Activate(network.Server);
        await using var other = await TestClient.ConnectAsync(Options("anna"), name);
        await other.SayAsync(name, me.Nick + ": bist du da?");
        await TestApp.UntilAsync(() => !app.Notifications.IsEmpty, "Benachrichtigung");

        await old.DisposeAsync();
        await TestApp.UntilAsync(() => network.Nick == me.Nick, "Nick zurück");
    }

    [Fact]
    public async Task Query_TakesTheSpellingOfTheOther()
    {
        await using var app = new TestApp();
        var network = app.Add(Options("max"));
        await TestApp.UntilAsync(() => network.IsConnected, "Verbindung");
        app.Chat.Submit(network.Server, "/msg nickserv help");
        await TestApp.UntilAsync(() => network.Buffers.Any(b => b.Name == "NickServ"), "Antwort von NickServ");
        Assert.Single(network.Buffers, b => b.Kind == BufferKind.Query);
    }

    [Fact]
    public async Task Unread_HighlightsAndNotifications()
    {
        await using var app = new TestApp();
        var me = Options("max");
        var name = "#" + TestClient.Unique("raum");
        var network = app.Add(me);
        await TestApp.UntilAsync(() => network.IsConnected, "Verbindung");
        Assert.Null(app.Chat.Submit(network.Server, "/join " + name));
        var buffer = await app.BufferAsync(name);
        Assert.Same(buffer, app.Chat.Active);
        await using var other = await TestClient.ConnectAsync(Options("anna"), name);

        await other.SayAsync(name, "gelesen");
        await TestApp.MessageAsync(buffer, "gelesen");
        Assert.Equal(0, buffer.Unread);

        app.Chat.Activate(network.Server);
        var first = await other.SayAsync(name, "ungelesen");
        await other.SayAsync(name, me.Nick + ": huhu");
        await other.SayAsync(me.Nick, "privat");
        var query = await app.BufferAsync(other.Session.Nick);
        await TestApp.UntilAsync(() => query.Unread == 1, "privat ungelesen");
        Assert.Equal((2, 1), (buffer.Unread, buffer.Highlights));
        Assert.Equal([$"{other.Session.Nick} in {name}", other.Session.Nick], app.Notifications.Select(n => n.Title));

        app.Chat.Activate(buffer);
        Assert.Equal(0, buffer.Unread);
        Assert.Equal(first.MsgId, (await TestApp.AllAsync(buffer)).Single(m => m.Id == buffer.MarkerId).MsgId);

        // Fenster im Hintergrund: Auch der offene Channel zählt wieder.
        app.Chat.SetWindowActive(false);
        await other.SayAsync(name, "während du weg warst");
        await TestApp.UntilAsync(() => buffer.Unread == 1, "ungelesen im Hintergrund");
        app.Chat.SetWindowActive(true);
        Assert.Equal((0, "während du weg warst"), (buffer.Unread, (await TestApp.AllAsync(buffer)).Single(m => m.Id == buffer.MarkerId).Text));
    }

    [Fact]
    public async Task Restart_RejoinsAndLoadsWhatWasMissed()
    {
        await using var app = new TestApp();
        var name = "#" + TestClient.Unique("raum");
        await using var other = await TestClient.ConnectAsync(Options("anna"), name);
        await other.SayAsync(name, "vor dem Beitritt");
        var network = app.Add(Options("max"));
        await TestApp.UntilAsync(() => network.IsConnected, "Verbindung");
        app.Chat.Submit(network.Server, "/join " + name);
        var buffer = await app.BufferAsync(name);
        Assert.Null(app.Chat.Submit(buffer, "eins\nzwei"));
        await TestApp.MessageAsync(buffer, "zwei");
        await TestApp.MessageAsync(buffer, "vor dem Beitritt");
        Assert.Equal(0, buffer.Unread);

        await app.RestartAsync(async () => { await other.SayAsync(name, "verpasst 1"); await other.SayAsync(name, "verpasst 2"); });
        buffer = await app.BufferAsync(name);
        await TestApp.MessageAsync(buffer, "verpasst 2");
        Assert.Equal(["vor dem Beitritt", "eins", "zwei", "verpasst 1", "verpasst 2"], (await TestApp.AllAsync(buffer)).Where(m => m.IsText).Select(m => m.Text));
        await TestApp.UntilAsync(() => buffer.Unread == 2, "zwei ungelesen");
        Assert.DoesNotContain(app.Notifications, n => n.Text.StartsWith("verpasst"));
    }

    [Fact]
    public async Task Close_LeavesForGood()
    {
        await using var app = new TestApp();
        var name = "#" + TestClient.Unique("raum");
        await using var other = await TestClient.ConnectAsync(Options("anna"), name);
        var network = app.Add(Options("max"));
        await TestApp.UntilAsync(() => network.IsConnected, "Verbindung");
        app.Chat.Submit(network.Server, "/join " + name);
        var buffer = await app.BufferAsync(name);
        await other.WaitForMembersAsync(name, network.Nick);
        app.Chat.CloseBuffer(buffer);
        await other.WaitForAsync<ActivityReceived>(a => a.Kind == ActivityKind.Part);
        await other.SayAsync(name, "noch da?");
        await app.RestartAsync();
        await TestApp.UntilAsync(() => app.Chat.Networks[0].IsConnected, "Verbindung");
        await Task.Delay(300);
        Assert.DoesNotContain(app.Chat.AllBuffers, b => b.Name == name);
    }

    [Fact]
    public async Task Commands_ReportMistakes()
    {
        await using var app = new TestApp();
        var network = app.Add(Options("max"), connect: false);
        Assert.Equal("Keine Verbindung", app.Chat.Submit(network.Server, "/join #a"));
        app.Chat.Connect(network);
        await TestApp.UntilAsync(() => network.IsConnected, "Verbindung");
        Assert.Contains("/gibtsnicht", app.Chat.Submit(network.Server, "/gibtsnicht"));
        Assert.Contains("nur Befehle", app.Chat.Submit(network.Server, "hallo"));
        Assert.Contains("/msg Nick Text", app.Chat.Submit(network.Server, "/msg nur"));
        Assert.Equal(["/join "], app.Chat.Complete(network.Server, "/jo", true));
        app.Chat.Submit(network.Server, "/whois " + network.Nick);
        await TestApp.UntilAsync(() => TestApp.AllAsync(network.Server).Result.Any(m => m.Text.Contains("End of /WHOIS")), "WHOIS");
    }
}
