using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using Irc.Client;

namespace Irc.IntegrationTests;

internal sealed class TestClient : IAsyncDisposable
{
    private static int _counter;
    private readonly BlockingCollection<IrcEvent> _events = [];

    public TestClient(IrcOptions options) => Session = new(options, _events.Add);

    public IrcSession Session { get; }

    /// <summary>Eindeutiger Name, damit sich Tests auf demselben Server nicht stören.</summary>
    public static string Unique(string prefix) => $"{prefix}{Environment.ProcessId % 1000}x{Interlocked.Increment(ref _counter)}";

    public static async Task<TestClient> ConnectAsync(IrcOptions options, params string[] channels)
    {
        var client = new TestClient(options);
        client.Session.Start(channels.Select(c => KeyValuePair.Create(c, "")));
        await client.WaitForAsync<StateChanged>(s => s.State == ConnectionState.Connected);
        foreach (var channel in channels) await client.WaitForMembersAsync(channel);
        return client;
    }

    public Task<T> WaitForAsync<T>(Func<T, bool>? match = null) where T : IrcEvent => Task.Run(() =>
    {
        var seen = new List<IrcEvent>();
        while (_events.TryTake(out var e, 10_000))
        {
            if (e is T found && (match?.Invoke(found) ?? true)) return found;
            seen.Add(e);
        }
        throw new TimeoutException($"{typeof(T).Name} kam nicht. Gesehen:\n{string.Join('\n', seen.TakeLast(15))}");
    });

    public async Task<IrcChannel> WaitForMembersAsync(string channel, params string[] nicks) =>
        (await WaitForAsync<ChannelChanged>(e => Session.Names.Equals(e.Channel.Name, channel) && e.Channel.Joined
            && nicks.Append(Session.Nick).All(n => e.Channel.Members.ContainsKey(Session.Names.Fold(n))))).Channel;

    public async Task<TextReceived> SayAsync(string target, string text, string? replyTo = null)
    {
        Assert.True(Session.SendText(target, text, replyTo: replyTo));
        return await WaitForAsync<TextReceived>(t => t.Own && t.Text == text);
    }

    public ValueTask DisposeAsync() => Session.DisposeAsync();
}

/// <summary>Leitet Verbindungen weiter und kann sie kappen oder verstummen lassen.</summary>
internal sealed class FaultyProxy : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly ConcurrentBag<TcpClient> _open = [];
    private volatile bool _silent;

    public FaultyProxy(int target)
    {
        _listener.Start();
        _ = AcceptAsync(target);
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public void Cut()
    {
        while (_open.TryTake(out var client)) client.Close();
        _silent = false;
    }

    public void GoSilent() => _silent = true;

    private async Task AcceptAsync(int target)
    {
        try
        {
            while (true)
            {
                var inner = await _listener.AcceptTcpClientAsync();
                var outer = new TcpClient();
                await outer.ConnectAsync(IPAddress.Loopback, target);
                _open.Add(inner);
                _open.Add(outer);
                _silent = false;
                _ = CopyAsync(inner, outer);
                _ = CopyAsync(outer, inner);
            }
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException) { }
    }

    private async Task CopyAsync(TcpClient from, TcpClient to)
    {
        var buffer = new byte[4096];
        try
        {
            int read;
            while ((read = await from.GetStream().ReadAsync(buffer)) > 0)
                if (!_silent) await to.GetStream().WriteAsync(buffer.AsMemory(0, read));
            to.Close();
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { }
    }

    public void Dispose()
    {
        _listener.Stop();
        Cut();
    }
}
