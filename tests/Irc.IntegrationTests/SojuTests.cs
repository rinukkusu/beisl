using App.Core;
using Irc.Client;

namespace Irc.IntegrationTests;

/// <summary>Ein soju-Bouncer, der sich in einem eigenen Docker-Netz mit einem eigenen Ergo verbindet.</summary>
public sealed class SojuServer : IAsyncLifetime
{
    private const string Image = "codeberg.org/emersion/soju:latest";
    public const string Password = "geheim123";
    private readonly string _id = "irc-client-test-" + Guid.NewGuid().ToString("N")[..8];
    private readonly string _config = Path.Combine(Path.GetTempPath(), $"irc-client-soju-{Guid.NewGuid():N}");

    public int Port { get; private set; }
    public int ErgoPort { get; private set; }
    private string ConfigMount => $"{_config}:/soju-config:ro";

    public async Task InitializeAsync()
    {
        await File.WriteAllTextAsync(_config, "listen irc+insecure://0.0.0.0:6667\ndb sqlite3 /db/soju.db\nmessage-store db\nhostname bouncer.test\n");
        await ErgoServer.DockerAsync("network", "create", _id);
        await Task.WhenAll(
            ErgoServer.DockerAsync("run", "-d", "--rm", "--label", "irc-client-test", "--name", _id + "-ergo", "--network", _id, "--network-alias", "ergo",
                "-p", "127.0.0.1::6667", "-e", "ERGO__FAKELAG__ENABLED=false", "-e", """ERGO__SERVER__IP_LIMITS={"count":false,"throttle":false}""", ErgoServer.Image),
            ErgoServer.DockerAsync(["run", "-i", "--rm", "-v", _id + ":/db", "-v", ConfigMount, "--entrypoint", "/sojudb", Image,
                "-config", "/soju-config", "create-user", "max", "-admin"], Password + "\n"));
        await ErgoServer.DockerAsync("run", "-d", "--rm", "--label", "irc-client-test", "--name", _id + "-soju", "--network", _id,
            "-v", _id + ":/db", "-v", ConfigMount, "-p", "127.0.0.1::6667", Image, "-config", "/soju-config");
        (Port, ErgoPort) = (await ErgoServer.PortAsync(_id + "-soju", 6667), await ErgoServer.PortAsync(_id + "-ergo", 6667));
        await Task.WhenAll(ErgoServer.WaitForGreetingAsync(Port), ErgoServer.WaitForGreetingAsync(ErgoPort));
    }

    public async Task DisposeAsync()
    {
        await ErgoServer.DockerAsync("rm", "-f", _id + "-soju", _id + "-ergo");
        await Task.WhenAll(ErgoServer.DockerAsync("network", "rm", _id), ErgoServer.DockerAsync("volume", "rm", _id));
        File.Delete(_config);
    }
}

public sealed class SojuTests(SojuServer soju) : IClassFixture<SojuServer>
{
    private IrcOptions Bouncer => new() { Host = "127.0.0.1", Port = soju.Port, Tls = false, Nick = "max", SaslUser = "max" };

    [Fact]
    public async Task Networks_HistoryAndReadStateComeFromBouncer()
    {
        var other = await TestClient.ConnectAsync(new() { Host = "127.0.0.1", Port = soju.ErgoPort, Tls = false, Nick = "anna", LinesPerSecond = 1000 }, "#raum");
        await using var _ = other;
        await using var app = new TestApp();
        var bouncer = app.Add(Bouncer, SojuServer.Password);
        await TestApp.UntilAsync(() => bouncer.IsConnected, "Bouncer");

        // Ein neues Netzwerk am Bouncer taucht von selbst auf und verbindet sich.
        bouncer.Session!.SendRaw("BOUNCER ADDNETWORK name=Ergo;host=ergo;port=6667;tls=0;nickname=max");
        var network = await TestApp.UntilAsync(() => app.Chat.Networks.FirstOrDefault(n => n.Name == "Ergo" && n.IsConnected), "Netzwerk vom Bouncer");
        Assert.Equal(bouncer.Id, network.Record.ParentId);
        var buffer = await TestApp.UntilAsync(() =>
        {
            // Der Bouncer braucht einen Moment, bis er selbst verbunden ist.
            app.Chat.Submit(network.Server, "/join #raum");
            return app.Chat.AllBuffers.FirstOrDefault(b => b.Name == "#raum" && b.IsActive);
        }, "Channel über den Bouncer");
        await other.WaitForMembersAsync("#raum", "max");
        await other.SayAsync("#raum", "hallo über soju");
        var hello = await TestApp.MessageAsync(buffer, "hallo über soju");
        app.Chat.Submit(buffer, "selber hallo", hello.MsgId);
        Assert.Equal("hallo über soju", (await TestApp.MessageAsync(buffer, "selber hallo")).ReplyText);

        // Während der Client aus ist, liest der Bouncer weiter mit.
        await app.RestartAsync(async () =>
        {
            await other.SayAsync("#raum", "verpasst");
            await other.SayAsync("max", "privat verpasst");
        });
        buffer = await app.BufferAsync("#raum");
        await TestApp.MessageAsync(buffer, "verpasst");
        await TestApp.UntilAsync(() => buffer.Unread == 1, "eine ungelesen");
        var query = await app.BufferAsync("anna");
        await TestApp.MessageAsync(query, "privat verpasst");
        await TestApp.UntilAsync(() => query.Unread == 1, "privat ungelesen");
        Assert.Equal(["hallo über soju", "selber hallo", "verpasst"], (await TestApp.AllAsync(buffer)).Where(m => m.IsText).Select(m => m.Text));

        // Ein zweites Gerät liest; hier verschwindet die Zahl.
        await using var phone = new TestApp();
        phone.Add(Bouncer, SojuServer.Password);
        var there = await phone.BufferAsync("#raum");
        await TestApp.MessageAsync(there, "verpasst");
        await other.SayAsync("#raum", "noch eine");
        await TestApp.MessageAsync(there, "noch eine");
        await TestApp.UntilAsync(() => buffer.Unread == 2 && there.Unread > 0, "zwei ungelesen");
        phone.Chat.Activate(there);
        await TestApp.UntilAsync(() => buffer.Unread == 0, "auf dem anderen Gerät gelesen");
    }
}
