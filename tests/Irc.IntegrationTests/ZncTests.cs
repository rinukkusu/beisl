using App.Core;
using Irc.Client;

namespace Irc.IntegrationTests;

/// <summary>Ein ZNC ohne SASL-Modul, das sich in einem eigenen Docker-Netz mit einem eigenen Ergo verbindet.</summary>
public sealed class ZncServer : IAsyncLifetime
{
    public const string Password = "geheim123";
    private const string Config = $"""
        Version = 1.9.1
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
            "--user", "znc", "-e", "CONFIG=" + Config, "--entrypoint", "sh", "znc:1.9.1", "-c",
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

    [Fact]
    public async Task Login_ChatAndMissedMessages()
    {
        await using var other = await TestClient.ConnectAsync(new() { Host = "127.0.0.1", Port = znc.ErgoPort, Tls = false, Nick = "anna", LinesPerSecond = 1000 }, "#raum");
        await other.WaitForMembersAsync("#raum", "max");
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
    public async Task WrongPassword_StopsWithMessage()
    {
        await using var app = new TestApp();
        var network = app.Add(Bouncer, "falsch");
        await TestApp.UntilAsync(() => network.State.State == ConnectionState.Failed, "abgelehnt");
        Assert.Contains("Anmeldung fehlgeschlagen", network.State.Detail);
    }
}
