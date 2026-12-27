using Irc.Client;

namespace Irc.IntegrationTests;

[Collection("Ergo")]
public sealed class ErgoTests(ErgoServer server)
{
    private static string? _fingerprint;

    private async Task<IrcOptions> TrustedAsync(string nick)
    {
        var options = new IrcOptions { Host = "127.0.0.1", Port = server.TlsPort, Nick = nick, LinesPerSecond = 1000, FirstRetryDelay = TimeSpan.FromMilliseconds(100) };
        if (_fingerprint is null)
        {
            await using var client = new TestClient(options);
            client.Session.Start([]);
            _fingerprint = (await client.WaitForAsync<StateChanged>(s => s.State == ConnectionState.Failed)).UntrustedFingerprint;
        }
        return options with { TrustedFingerprint = _fingerprint };
    }

    private async Task<TestClient> ConnectAsync(string prefix, params string[] channels) =>
        await TestClient.ConnectAsync(await TrustedAsync(TestClient.Unique(prefix)), channels);

    [Fact]
    public async Task Tls_OnlyWithTrustedCertificate()
    {
        var options = await TrustedAsync(TestClient.Unique("tls"));
        Assert.Equal(64, options.TrustedFingerprint!.Length);

        await using var wrong = new TestClient(options with { TrustedFingerprint = new('A', 64) });
        wrong.Session.Start([]);
        var failed = await wrong.WaitForAsync<StateChanged>(s => s.State == ConnectionState.Failed);
        Assert.Equal(options.TrustedFingerprint, failed.UntrustedFingerprint);

        await using var trusted = await TestClient.ConnectAsync(options);
        Assert.True(trusted.Session.CanReply);
        Assert.True(trusted.Session.HasHistory);
        Assert.Equal("ErgoTest", trusted.Session.Features.Network);
    }

    [Fact]
    public async Task Sasl_RightAndWrongPassword()
    {
        var options = await TrustedAsync(TestClient.Unique("sasl"));
        await using (var client = await TestClient.ConnectAsync(options))
        {
            client.Session.SendText("NickServ", "REGISTER geheim123");
            await client.WaitForAsync<TextReceived>(t => t.Text.Contains("Account created", StringComparison.OrdinalIgnoreCase));
        }
        await using (var client = await TestClient.ConnectAsync(options with { SaslUser = options.Nick, SaslPassword = "geheim123" }))
        {
            client.Session.SendText("NickServ", "INFO");
            await client.WaitForAsync<TextReceived>(t => t.Text.Contains("Account: " + options.Nick));
        }
        await using var wrong = new TestClient(options with { SaslUser = options.Nick, SaslPassword = "falsch" });
        wrong.Session.Start([]);
        Assert.Contains("fehlgeschlagen", (await wrong.WaitForAsync<StateChanged>(s => s.State == ConnectionState.Failed)).Detail);
    }

    [Fact]
    public async Task Channel_MembersFollowEveryChange()
    {
        var name = "#" + TestClient.Unique("raum");
        await using var a = await ConnectAsync("anna", name);
        await using var b = await ConnectAsync("bert", name.ToUpperInvariant());
        var (nickA, nickB) = (a.Session.Nick, b.Session.Nick);
        var channel = await a.WaitForMembersAsync(name, nickB);
        Assert.Contains('@', channel.Members[nickA].Prefixes);

        a.Session.Send("MODE", name, "+v", nickB);
        await b.WaitForAsync<ActivityReceived>(x => x.Kind == ActivityKind.Mode && x.Subject == "+v " + nickB);
        Assert.Equal("+", b.Session.FindChannel(name)!.Members[nickB].Prefixes);

        a.Session.Send("TOPIC", name, "Neues Thema");
        await b.WaitForAsync<ChannelChanged>(c => c.Channel.Topic == "Neues Thema");

        b.Session.Send("AWAY", "kurz weg");
        await a.WaitForAsync<ChannelChanged>(c => c.Channel.Members.GetValueOrDefault(nickB)?.Away == true);

        var renamed = TestClient.Unique("berta");
        b.Session.Send("NICK", renamed);
        await a.WaitForAsync<ActivityReceived>(x => x.Kind == ActivityKind.Nick && x.Subject == renamed);
        Assert.Equal("+", channel.Members[renamed].Prefixes);
        await b.WaitForAsync<OwnNickChanged>(n => n.Nick == renamed);
        Assert.True(b.Session.IsMe(renamed));

        a.Session.Send("KICK", name, renamed, "raus");
        var kick = await b.WaitForAsync<ActivityReceived>(x => x.Kind == ActivityKind.Kick);
        Assert.Equal((renamed, "raus"), (kick.Subject, kick.Reason));
        Assert.False(b.Session.FindChannel(name)!.Joined);

        b.Session.Join(name);
        await a.WaitForMembersAsync(name, renamed);
        b.Session.Part(name, "tschüss");
        await a.WaitForAsync<ActivityReceived>(x => x.Kind == ActivityKind.Part && x.Reason == "tschüss");
        await b.WaitForAsync<ChannelParted>();
        Assert.Equal([nickA], channel.Members.Keys);
    }

    [Fact]
    public async Task Messages_RepliesReactionsAndLongText()
    {
        var name = "#" + TestClient.Unique("text");
        await using var a = await ConnectAsync("anna", name);
        await using var b = await ConnectAsync("bert", name);

        var sent = await a.SayAsync(name, "Hallo 😀");
        var received = await b.WaitForAsync<TextReceived>(t => t.Text == "Hallo 😀");
        Assert.Equal((sent.MsgId, false, name), (received.MsgId, received.Own, received.Target));
        Assert.NotNull(sent.MsgId);

        await b.SayAsync(name, "Antwort", sent.MsgId);
        Assert.Equal(sent.MsgId, (await a.WaitForAsync<TextReceived>(t => t.Text == "Antwort")).ReplyTo);

        Assert.True(b.Session.SendReaction(name, sent.MsgId!, "👍", add: true));
        var reaction = await a.WaitForAsync<ReactionReceived>();
        Assert.Equal((sent.MsgId, "👍", true), (reaction.MsgId, reaction.Emoji, reaction.Added));
        Assert.True(b.Session.SendReaction(name, sent.MsgId!, "👍", add: false));
        Assert.False((await a.WaitForAsync<ReactionReceived>()).Added);

        a.Session.SendText(name, "winkt", TextKind.Action);
        Assert.Equal("winkt", (await b.WaitForAsync<TextReceived>(t => t.Kind == TextKind.Action)).Text);

        // Lange Nachrichten kommen in Teilen, aber vollständig an.
        var text = string.Join(' ', Enumerable.Range(0, 200).Select(i => $"wört{i}"));
        a.Session.SendText(name, text);
        var got = "";
        while (got.Length < text.Length)
            got = (got + " " + (await b.WaitForAsync<TextReceived>()).Text).Trim();
        Assert.Equal(text, got);

        // Private Nachrichten landen auf beiden Seiten beim Gegenüber.
        Assert.Equal(b.Session.Nick, (await a.SayAsync(b.Session.Nick, "psst")).Target);
        Assert.Equal(a.Session.Nick, (await b.WaitForAsync<TextReceived>(t => t.Text == "psst")).Target);
    }

    [Fact]
    public async Task Reconnect_AfterCutRejoinsAndCatchesUp()
    {
        var name = "#" + TestClient.Unique("weg");
        using var proxy = new FaultyProxy(server.TlsPort);
        await using var a = await ConnectAsync("anna", name);
        await using var b = await TestClient.ConnectAsync(await TrustedAsync(TestClient.Unique("bert")) with { Port = proxy.Port }, name);
        var before = await a.SayAsync(name, "vorher");
        await b.WaitForAsync<TextReceived>(t => t.Text == "vorher");

        proxy.Cut();
        await b.WaitForAsync<StateChanged>(s => s.State == ConnectionState.Waiting);
        Assert.False(b.Session.FindChannel(name)!.Joined);
        Assert.False(b.Session.SendText(name, "geht nicht"));
        await a.SayAsync(name, "verpasst");
        await b.WaitForMembersAsync(name, a.Session.Nick);

        var page = await b.Session.GetLatestHistoryAsync(name, before.Time);
        Assert.True(page.Complete);
        Assert.Contains("verpasst", page.Events.OfType<TextReceived>().Select(t => t.Text));
        Assert.All(page.Events, e => Assert.True(e.Time >= before.Time));
    }

    [Fact]
    public async Task Reconnect_WhenServerFallsSilent()
    {
        using var proxy = new FaultyProxy(server.TlsPort);
        await using var client = await TestClient.ConnectAsync(await TrustedAsync(TestClient.Unique("still")) with
        {
            Port = proxy.Port, PingAfter = TimeSpan.FromMilliseconds(500), PingTimeout = TimeSpan.FromMilliseconds(500),
        });
        await Task.Delay(1500); // Antwortet der Server auf PING, bleibt die Verbindung bestehen.
        Assert.Equal(ConnectionState.Connected, client.Session.State);
        proxy.GoSilent();
        Assert.Equal("Zeitüberschreitung", (await client.WaitForAsync<StateChanged>(s => s.State == ConnectionState.Waiting)).Detail);
        await client.WaitForAsync<StateChanged>(s => s.State == ConnectionState.Connected);
    }

    [Fact]
    public async Task History_PagesTargetsAndReactions()
    {
        var name = "#" + TestClient.Unique("alt");
        await using var a = await ConnectAsync("anna", name);
        var start = DateTime.UtcNow.AddSeconds(-1);
        for (var i = 0; i < 12; i++) await a.SayAsync(name, $"n{i}");
        var last = await a.SayAsync(name, "n12");
        a.Session.SendReaction(name, last.MsgId!, "🎉", add: true);
        await a.WaitForAsync<ReactionReceived>();

        var latest = await a.Session.GetLatestHistoryAsync(name, null);
        Assert.Equal(Enumerable.Range(0, 13).Select(i => $"n{i}"), latest.Events.OfType<TextReceived>().Select(t => t.Text));
        Assert.Equal("🎉", Assert.Single(latest.Events.OfType<ReactionReceived>()).Emoji);
        var fifth = latest.Events.OfType<TextReceived>().ElementAt(5);
        var older = await a.Session.GetHistoryBeforeAsync(name, fifth.Time);
        Assert.Superset(new HashSet<string>(["n0", "n4", "n5"]), older.Events.OfType<TextReceived>().Select(t => t.Text).ToHashSet());
        Assert.All(older.Events, e => Assert.True(e.Time <= fifth.Time));
        Assert.Contains(name, await a.Session.GetHistoryTargetsAsync(start));

        var denied = await a.Session.GetLatestHistoryAsync("#" + TestClient.Unique("fremd"), null);
        Assert.False(denied.Complete);
    }

    [Fact]
    public async Task ReadMarker_ReachesOtherSession()
    {
        var options = await TrustedAsync(TestClient.Unique("lese"));
        var name = "#" + TestClient.Unique("raum");
        await using (var client = await TestClient.ConnectAsync(options))
        {
            client.Session.SendText("NickServ", "REGISTER geheim123");
            await client.WaitForAsync<TextReceived>(t => t.Text.Contains("Account created", StringComparison.OrdinalIgnoreCase));
        }
        options = options with { SaslUser = options.Nick, SaslPassword = "geheim123" };
        await using var a = await TestClient.ConnectAsync(options, name);
        await using var b = await TestClient.ConnectAsync(options, name);
        var said = await a.SayAsync(name, "gelesen");
        a.Session.MarkRead(name, said.Time);
        var marker = await b.WaitForAsync<ReadMarkerReceived>(m => m.Target == name && m.Time > said.Time.AddSeconds(-1));
        Assert.Equal(said.Time, marker.Time, TimeSpan.FromMilliseconds(2));
    }

    [Fact]
    public async Task Nick_InUse_FallsBack()
    {
        await using var first = await ConnectAsync("doppelt");
        await using var second = await TestClient.ConnectAsync(await TrustedAsync(first.Session.Nick));
        Assert.Equal(first.Session.Nick + "_", second.Session.Nick);
    }
}
