using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Irc.Client;

namespace Irc.Tests;

/// <summary>Fälle, die sich mit einem echten Server schlecht erzeugen lassen.</summary>
public sealed class SessionTests : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly BlockingCollection<IrcEvent> _events = [];
    private IrcSession? _session;
    private StreamReader _reader = null!;
    private Stream _stream = null!;

    public SessionTests() => _listener.Start();

    private IrcOptions Options => new()
    {
        Host = "127.0.0.1", Port = ((IPEndPoint)_listener.LocalEndpoint).Port, Tls = false, Nick = "ich",
        FirstRetryDelay = TimeSpan.FromMilliseconds(50),
    };

    private async Task StartAsync(IrcOptions options)
    {
        _session = new(options, _events.Add);
        _session.Start([]);
        await AcceptAsync();
    }

    private async Task AcceptAsync()
    {
        _stream = (await _listener.AcceptTcpClientAsync().WaitAsync(TimeSpan.FromSeconds(5))).GetStream();
        _reader = new(_stream);
    }

    private async Task SendAsync(string line, Encoding? encoding = null) => await _stream.WriteAsync((encoding ?? Encoding.UTF8).GetBytes(line + "\r\n"));

    private async Task<string> ExpectAsync(string start)
    {
        while (await _reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5)) is { } line)
            if (line.StartsWith(start)) return line;
        throw new EndOfStreamException(start);
    }

    private T WaitFor<T>(Func<T, bool>? match = null) where T : IrcEvent
    {
        while (_events.TryTake(out var e, 5000))
            if (e is T found && (match?.Invoke(found) ?? true)) return found;
        throw new TimeoutException(typeof(T).Name);
    }

    [Fact]
    public async Task Plain_AfterMultilineCapabilities()
    {
        await StartAsync(Options with { SaslUser = "konto", SaslPassword = "geheim" });
        await ExpectAsync("CAP LS 302");
        await SendAsync(":s CAP * LS * :multi-prefix server-time");
        await SendAsync(":s CAP * LS :sasl=PLAIN,EXTERNAL batch");
        Assert.Equal("CAP REQ :server-time batch multi-prefix sasl", await ExpectAsync("CAP REQ"));
        await SendAsync(":s CAP ich ACK :server-time batch multi-prefix sasl");
        await ExpectAsync("AUTHENTICATE PLAIN");
        await SendAsync("AUTHENTICATE +");
        Assert.Equal("AUTHENTICATE " + Convert.ToBase64String("\0konto\0geheim"u8), await ExpectAsync("AUTHENTICATE"));
        await SendAsync(":s 903 ich :ok");
        await ExpectAsync("CAP END");
        await SendAsync(":s 001 ich :Willkommen");
        await SendAsync(":s 422 ich :kein motd");
        WaitFor<StateChanged>(s => s.State == ConnectionState.Connected);
    }

    [Fact]
    public async Task Plain_IsNotSentWithoutTls()
    {
        // Mit Punkt am Ende erkennt der Client den Namen nicht als eigenen Rechner, erreicht wird er trotzdem.
        await StartAsync(Options with { Host = "localhost.", SaslPassword = "geheim" });
        await SendAsync(":s CAP * LS :sasl=PLAIN");
        await SendAsync(":s CAP ich ACK :sasl");
        Assert.Contains("TLS", WaitFor<StateChanged>(s => s.State == ConnectionState.Failed).Detail);
    }

    [Fact]
    public async Task Scram_ServerMustProveItself()
    {
        await StartAsync(Options with { SaslPassword = "geheim" });
        await SendAsync(":s CAP * LS :sasl=SCRAM-SHA-256");
        await SendAsync(":s CAP ich ACK :sasl");
        await ExpectAsync("AUTHENTICATE SCRAM-SHA-256");
        await SendAsync(":s 903 ich :glaub mir einfach");
        Assert.Contains("Nachweis", WaitFor<StateChanged>(s => s.State == ConnectionState.Failed).Detail);
    }

    [Fact]
    public async Task MissingSasl_StopsInsteadOfConnectingUnprotected()
    {
        await StartAsync(Options with { SaslPassword = "geheim" });
        await SendAsync(":s CAP * LS :server-time");
        await ExpectAsync("CAP REQ");
        await SendAsync(":s CAP ich ACK :server-time");
        WaitFor<StateChanged>(s => s.State == ConnectionState.Failed);
    }

    [Theory]
    [InlineData("sasl=* znc.in/batch")]
    [InlineData("znc.in/batch")] // ältere Versionen
    public async Task Znc_WithoutSasl_GetsPass(string capabilities)
    {
        await StartAsync(Options with { SaslUser = "max/libera", SaslPassword = "geheim" });
        await SendAsync($":irc.znc.in CAP unknown-nick LS :batch {capabilities}");
        Assert.Equal("CAP REQ batch", (await ExpectAsync("CAP REQ")).Replace(":", ""));
        await SendAsync(":irc.znc.in CAP unknown-nick ACK :batch");
        Assert.Equal("PASS max/libera:geheim", await ExpectAsync("PASS"));
        await ExpectAsync("CAP END");
        await SendAsync(":irc.znc.in 464 ich :Invalid Password");
        Assert.Contains("Invalid Password", WaitFor<StateChanged>(s => s.State == ConnectionState.Failed).Detail);
    }

    [Fact]
    public async Task Znc_PassIsNotSentWithoutTls()
    {
        await StartAsync(Options with { Host = "localhost.", SaslPassword = "geheim" });
        await SendAsync(":irc.znc.in CAP unknown-nick LS :sasl=* znc.in/batch");
        Assert.Contains("TLS", WaitFor<StateChanged>(s => s.State == ConnectionState.Failed).Detail);
    }

    [Fact]
    public async Task OldServer_WithoutCapabilities_AndLatin1()
    {
        await StartAsync(Options);
        await ExpectAsync("USER");
        await SendAsync(":s 421 ich CAP :Unknown command");
        await SendAsync(":s 001 ich :Hallo");
        await SendAsync(":s 376 ich :Ende");
        await SendAsync(":du!u@h PRIVMSG ich :schöne Grüße", Encoding.Latin1);
        var text = WaitFor<TextReceived>();
        Assert.Equal(("du", "schöne Grüße", false), (text.Target, text.Text, text.Own));
        Assert.True(_session!.SendText("du", "auch"));
        await ExpectAsync("PRIVMSG du auch");
        Assert.True(WaitFor<TextReceived>().Own);
    }

    [Fact]
    public async Task Disconnects_AreExplained()
    {
        await StartAsync(Options);
        await ExpectAsync("USER");
        ((NetworkStream)_stream).Socket.LingerState = new(true, 0); // hartes Ende statt Abmeldung
        ((NetworkStream)_stream).Socket.Close();
        _listener.Stop();
        Assert.Equal("Verbindung vom Server getrennt", WaitFor<StateChanged>(s => s.State == ConnectionState.Waiting).Detail);
        Assert.Equal("Der Server nimmt keine Verbindung an", WaitFor<StateChanged>(s => s.State == ConnectionState.Waiting).Detail);
    }

    [Fact]
    public void UnknownHost_IsExplained()
    {
        _session = new(Options with { Host = "beisl.invalid" }, _events.Add);
        _session.Start([]);
        Assert.Equal("Server nicht gefunden oder kein Netz", WaitFor<StateChanged>(s => s.State == ConnectionState.Waiting).Detail);
    }

    [Fact]
    public async Task HugeLine_IsSkipped()
    {
        await StartAsync(Options);
        await SendAsync(":x!u@h PRIVMSG ich :" + new string('a', 200_000));
        await SendAsync(":x!u@h PRIVMSG ich :danach");
        Assert.Equal("danach", WaitFor<TextReceived>().Text);
    }

    [Fact]
    public async Task Reconnects_AndFloodIsSlowedDown()
    {
        await StartAsync(Options);
        _stream.Close();
        Assert.NotNull(WaitFor<StateChanged>(s => s.State == ConnectionState.Waiting).RetryAt);
        await AcceptAsync();
        await SendAsync(":s 001 ich :Hallo\r\n:s 376 ich :Ende");
        WaitFor<StateChanged>(s => s.State == ConnectionState.Connected);
        var started = Environment.TickCount64;
        for (var i = 0; i < 10; i++) _session!.SendText("#a", $"n{i}");
        await ExpectAsync("PRIVMSG #a n7");
        Assert.InRange(Environment.TickCount64 - started, 0, 500);
        await ExpectAsync("PRIVMSG #a n9");
        Assert.InRange(Environment.TickCount64 - started, 1000, 4000);
    }

    [Fact]
    public async Task WakeUp_FindsDeadConnection()
    {
        await StartAsync(Options with { CheckTimeout = TimeSpan.FromMilliseconds(300) });
        await ExpectAsync("USER");
        await SendAsync(":s 001 ich :Willkommen");
        await SendAsync(":s 422 ich :kein motd");
        WaitFor<StateChanged>(s => s.State == ConnectionState.Connected);

        _session!.WakeUp();
        await ExpectAsync("PING");
        await SendAsync(":s PONG s :client");
        await Task.Delay(600);
        Assert.Equal(ConnectionState.Connected, _session.State); // lebt noch, also bleibt sie

        _session.WakeUp();
        await ExpectAsync("PING"); // diesmal keine Antwort
        await AcceptAsync();
        await ExpectAsync("NICK");
    }

    public async ValueTask DisposeAsync()
    {
        if (_session is not null) await _session.DisposeAsync();
        _listener.Stop();
    }
}
