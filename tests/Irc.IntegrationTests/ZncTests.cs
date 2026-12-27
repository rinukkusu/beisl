using App.Core;
using Irc.Client;

namespace Irc.IntegrationTests;

/// <summary>Ein ZNC ohne SASL-Modul, das sich in einem eigenen Docker-Netz mit einem eigenen Ergo verbindet.</summary>
public sealed class ZncServer : IAsyncLifetime
{
    public const string Password = "geheim123";
    private const string Config = $"""
        Version = 1.10.3
        ConnectDelay = 0
        ServerThrottle = 0
        <Listener l>
            Port = 6667
            IPv4 = true
            IPv6 = false
            SSL = false
        </Listener>
        <User max>
            Admin = true
            Nick = max
            Ident = max
            <Pass password>
                Method = plain
                Hash = {Password}
            </Pass>
            <Network ergo>
                Server = ergo 6667
                <Chan #raum>
                </Chan>
            </Network>
        </User>
        <User zwei>
            Nick = zwei
            Ident = zwei
            AutoClearChanBuffer = false
            AutoClearQueryBuffer = false
            PrependTimestamp = true
            <Pass password>
                Method = plain
                Hash = {Password}
            </Pass>
            <Network ergo>
                Server = ergo 6667
                <Chan #zwei>
                </Chan>
            </Network>
        </User>
        """;
    private readonly string _id = "irc-client-test-" + Guid.NewGuid().ToString("N")[..8];

    public int Port { get; private set; }
    public int ErgoPort { get; private set; }

    public async Task InitializeAsync()
    {
        await ErgoServer.DockerAsync("network", "create", _id);
        await ErgoServer.DockerAsync("run", "-d", "--rm", "--label", "irc-client-test", "--name", _id + "-ergo", "--network", _id, "--network-alias", "ergo",
            "-p", "127.0.0.1::6667", "-e", "ERGO__FAKELAG__ENABLED=false", "-e", """ERGO__SERVER__IP_LIMITS={"count":false,"throttle":false}""", ErgoServer.Image);
        ErgoPort = await ErgoServer.PortAsync(_id + "-ergo", 6667);
        await ErgoServer.WaitForGreetingAsync(ErgoPort);
        await ErgoServer.DockerAsync("run", "-d", "--rm", "--label", "irc-client-test", "--name", _id + "-znc", "--network", _id, "-p", "127.0.0.1::6667",
            "--user", "znc", "-e", "CONFIG=" + Config, "--entrypoint", "sh", "znc:1.10.3", "-c",
            """mkdir -p /tmp/znc/configs && echo "$CONFIG" > /tmp/znc/configs/znc.conf && exec /opt/znc/bin/znc --foreground --datadir /tmp/znc""");
        Port = await ErgoServer.PortAsync(_id + "-znc", 6667);
        await ErgoServer.WaitForGreetingAsync(Port);
    }

    public async Task DisposeAsync()
    {
        await ErgoServer.DockerAsync("rm", "-f", _id + "-znc", _id + "-ergo");
        await ErgoServer.DockerAsync("network", "rm", _id);
    }
}

public sealed class ZncTests(ZncServer znc) : IClassFixture<ZncServer>
{
    private IrcOptions Bouncer => new() { Host = "127.0.0.1", Port = znc.Port, Tls = false, Nick = "max", SaslUser = "max/ergo" };

    // ZNC ist je nach Tempo schon vor uns im Channel, dann käme kein Ereignis mehr.
    private static Task BouncerJoinedAsync(TestClient other, string channel, string nick) =>
        TestApp.UntilAsync(() => other.Session.FindChannel(channel)?.Members.ContainsKey(nick) == true, "ZNC in " + channel);

    [Fact]
    public async Task Login_ChatAndMissedMessages()
    {
        await using var other = await TestClient.ConnectAsync(new() { Host = "127.0.0.1", Port = znc.ErgoPort, Tls = false, Nick = "anna", LinesPerSecond = 1000 }, "#raum");
        await BouncerJoinedAsync(other, "#raum", "max");
        await using var app = new TestApp();
        var network = app.Add(Bouncer, ZncServer.Password);
        await TestApp.UntilAsync(() => network.IsConnected, "ZNC");

        // Die Channels bringt ZNC von selbst mit.
        var buffer = await app.BufferAsync("#raum");
        await other.SayAsync("#raum", "hallo über znc");
        await TestApp.MessageAsync(buffer, "hallo über znc");
        app.Chat.Submit(buffer, "selber hallo");
        await TestApp.MessageAsync(buffer, "selber hallo");

        await app.RestartAsync(async () =>
        {
            await other.SayAsync("#raum", "verpasst");
            await other.SayAsync("max", "privat verpasst");
        });
        buffer = await app.BufferAsync("#raum");
        await TestApp.MessageAsync(buffer, "verpasst");
        await TestApp.MessageAsync(await app.BufferAsync("anna"), "privat verpasst");
        Assert.Equal(["hallo über znc", "selber hallo", "verpasst"], (await TestApp.AllAsync(buffer)).Where(m => m.IsText).Select(m => m.Text));
    }

    [Fact]
    public async Task KeptBuffer_ReachesEveryDeviceOnce()
    {
        // Ohne AutoClear schickt ZNC bei jedem Verbinden den ganzen Puffer.
        var bouncer = Bouncer with { Nick = "zwei", SaslUser = "zwei/ergo" };
        await using var other = await TestClient.ConnectAsync(new() { Host = "127.0.0.1", Port = znc.ErgoPort, Tls = false, Nick = "bert", LinesPerSecond = 1000 }, "#zwei");
        await BouncerJoinedAsync(other, "#zwei", "zwei");
        await using var desktop = new TestApp();
        var network = desktop.Add(bouncer, ZncServer.Password);
        await TestApp.UntilAsync(() => network.IsConnected, "ZNC");
        var buffer = await desktop.BufferAsync("#zwei");
        await other.SayAsync("#zwei", "eins");
        await other.SayAsync("zwei", "privat");
        await TestApp.MessageAsync(buffer, "eins");
        desktop.Chat.Submit(buffer, "selber");
        await TestApp.MessageAsync(buffer, "selber");
        await TestApp.MessageAsync(await desktop.BufferAsync("bert"), "privat");

        // Ein zweites Gerät bekommt alles, obwohl das erste die ganze Zeit verbunden war.
        await using var phone = new TestApp();
        phone.Add(bouncer, ZncServer.Password);
        var there = await phone.BufferAsync("#zwei");
        await TestApp.MessageAsync(there, "selber");
        await TestApp.MessageAsync(await phone.BufferAsync("bert"), "privat");

        await desktop.RestartAsync(async () => await other.SayAsync("#zwei", "verpasst"));
        buffer = await desktop.BufferAsync("#zwei");
        await TestApp.MessageAsync(buffer, "verpasst");
        await other.SayAsync("#zwei", "ende");
        await Task.WhenAll(TestApp.MessageAsync(buffer, "ende"), TestApp.MessageAsync(there, "ende"));
        string[] expected = ["eins", "selber", "verpasst", "ende"];
        Assert.Equal(expected, (await TestApp.AllAsync(buffer)).Where(m => m.IsText).Select(m => m.Text));
        Assert.Equal(expected, (await TestApp.AllAsync(there)).Where(m => m.IsText).Select(m => m.Text));
        Assert.Single(await TestApp.AllAsync(await desktop.BufferAsync("bert")), m => m.IsText);
    }

    [Fact]
    public async Task InfosOnOneDevice_DoNotDisturbTheOther()
    {
        await using var desktop = new TestApp();
        await using var phone = new TestApp();
        var here = desktop.Add(Bouncer, ZncServer.Password);
        var there = phone.Add(Bouncer, ZncServer.Password);
        await TestApp.UntilAsync(() => here.IsConnected && there.IsConnected, "ZNC");
        await desktop.BufferAsync("#raum");
        await phone.BufferAsync("#raum");
        var services = phone.Chat.OpenQuery(there, "NickServ");

        Assert.NotEmpty(await here.Session!.AskServiceAsync("NickServ", "INFO max"));
        await TestApp.UntilAsync(() => TestApp.AllAsync(there.Server).Result.Any(m => m.Nick == "NickServ"), "Antwort im Server-Fenster");
        Assert.Empty(await TestApp.AllAsync(services));
        Assert.Equal(0, services.Unread);
        Assert.Empty(phone.Notifications);
    }

    [Fact]
    public async Task WrongPassword_StopsWithMessage()
    {
        await using var app = new TestApp();
        var network = app.Add(Bouncer, "falsch");
        await TestApp.UntilAsync(() => network.State.State == ConnectionState.Failed, "abgelehnt");
        Assert.Contains("Anmeldung fehlgeschlagen", network.State.Detail);
    }
}
