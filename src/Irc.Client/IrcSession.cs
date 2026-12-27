using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Globalization;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Threading.Channels;
using Irc.Protocol;

namespace Irc.Client;

/// <summary>
/// Hält die Verbindung zu einem Netzwerk, verbindet neu und kennt Channels und Mitglieder.
/// Ereignisse kommen nacheinander von einem Hintergrund-Thread.
/// </summary>
public sealed partial class IrcSession : IAsyncDisposable
{
    private readonly IrcOptions _options;
    private readonly Action<IrcEvent> _emit;
    private readonly ConcurrentDictionary<string, IrcChannel> _channels = new();
    private readonly ConcurrentDictionary<string, string> _wanted = new(); // Channel -> Schlüssel
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _retryNow = new(0, 1), _checkNow = new(0, 1);
    private Channel<string> _outgoing = NewQueue();
    private volatile IrcTransport? _transport;
    private Task _running = Task.CompletedTask;
    private long _lastReceived, _receivedLines;
    private volatile bool _stopping;

    public IrcSession(IrcOptions options, Action<IrcEvent> emit) => (_options, _emit, Nick) = (options, emit, options.Nick);

    public string Nick { get; private set; }
    public ConnectionState State { get; private set; }
    public ServerFeatures Features { get; private set; } = new();
    public IEnumerable<IrcChannel> Channels => _channels.Values;
    public IrcNameComparer Names => Features.Names;

    public IrcChannel? FindChannel(string name) => _channels.GetValueOrDefault(Names.Fold(name));
    public bool HasCapability(string name) => _enabled.ContainsKey(name);
    public bool CanReply => HasCapability("message-tags") && HasCapability("echo-message");
    public bool HasHistory => HasCapability("draft/chathistory") && HasCapability("batch") && HasCapability("server-time");
    public bool IsBouncer => HasCapability("soju.im/bouncer-networks");
    public bool IsMe(string nick) => Names.Equals(nick, Nick);

    /// <param name="channels">Channels, die nach jedem Verbinden betreten werden, mit Schlüssel oder leer.</param>
    public void Start(IEnumerable<KeyValuePair<string, string>> channels)
    {
        foreach (var (name, key) in channels) _wanted[name] = key;
        NetworkChange.NetworkAvailabilityChanged += OnNetworkChanged;
        _running = Task.Run(RunAsync);
    }

    /// <summary>Wartezeit bis zum nächsten Versuch überspringen.</summary>
    public void RetryNow() => Signal(_retryNow);

    /// <summary>
    /// Nach dem Aufwachen oder einem Netzwechsel: wartet nicht länger mit dem nächsten Versuch
    /// und prüft eine scheinbar bestehende Verbindung sofort.
    /// </summary>
    public void WakeUp()
    {
        Signal(_retryNow);
        Signal(_checkNow);
    }

    private static void Signal(SemaphoreSlim semaphore)
    {
        try { semaphore.Release(); }
        catch (SemaphoreFullException) { }
    }

    public async Task StopAsync(string reason = "")
    {
        _stopping = true;
        NetworkChange.NetworkAvailabilityChanged -= OnNetworkChanged;
        if (_transport is { } transport && State == ConnectionState.Connected)
        {
            try
            {
                await transport.WriteLineAsync(new IrcMessage("QUIT", reason).ToString(), _stop.Token).WaitAsync(TimeSpan.FromSeconds(1));
                await _running.WaitAsync(TimeSpan.FromSeconds(1));
            }
            catch (Exception e) when (e is IOException or TimeoutException or OperationCanceledException or ObjectDisposedException) { }
        }
        await _stop.CancelAsync();
        await _running;
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        _stop.Dispose();
    }

    private void OnNetworkChanged(object? sender, NetworkAvailabilityEventArgs e)
    {
        if (e.IsAvailable) RetryNow();
    }

    private async Task RunAsync()
    {
        var attempt = 0;
        while (!_stop.IsCancellationRequested)
        {
            string detail;
            var started = Environment.TickCount64;
            try
            {
                SetState(new(ConnectionState.Connecting));
                detail = await ConnectOnceAsync();
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) { break; }
            catch (FatalIrcException e)
            {
                SetState(new(ConnectionState.Failed, e.Message, UntrustedFingerprint: (e as UntrustedCertificateException)?.Fingerprint));
                return;
            }
            catch (Exception e) when (e is IOException or SocketException or AuthenticationException or TimeoutException
                or ObjectDisposedException or OperationCanceledException)
            {
                detail = Describe(e);
            }
            if (_stopping || _stop.IsCancellationRequested) break;

            // Nach einer stabilen Verbindung wieder schnell versuchen.
            if (_registered && Environment.TickCount64 - started > 60_000) attempt = 0;
            var delay = TimeSpan.FromTicks(Math.Min(_options.MaxRetryDelay.Ticks,
                (long)(_options.FirstRetryDelay.Ticks * Math.Pow(2, Math.Min(attempt++, 20)) * (0.8 + Random.Shared.NextDouble() * 0.4))));
            while (_retryNow.Wait(0)) { }
            SetState(new(ConnectionState.Waiting, detail, DateTime.UtcNow + delay));
            try { await _retryNow.WaitAsync(delay, _stop.Token); }
            catch (OperationCanceledException) { break; }
        }
        SetState(new(ConnectionState.Disconnected));
    }

    /// <summary>Die Texte von .NET sind englisch und fehlen in der Android-App ganz, dort stünde nur "net_io_readfailure".</summary>
    private static string Describe(Exception e)
    {
        for (var inner = e; inner is not null; inner = inner.InnerException)
        {
            if (inner is SocketException socket)
                return socket.SocketErrorCode switch
                {
                    // So beendet Android Verbindungen, wenn das Handy zwischen WLAN und Mobilfunk wechselt.
                    SocketError.ConnectionAborted or SocketError.NetworkReset => "Verbindung unterbrochen, das Netz hat gewechselt oder war kurz weg",
                    SocketError.NetworkDown or SocketError.NetworkUnreachable or SocketError.HostUnreachable => "Kein Netz oder Server nicht erreichbar",
                    SocketError.HostNotFound or SocketError.TryAgain or SocketError.NoData => "Server nicht gefunden oder kein Netz",
                    SocketError.ConnectionRefused => "Der Server nimmt keine Verbindung an",
                    SocketError.ConnectionReset => "Verbindung vom Server getrennt",
                    SocketError.TimedOut => "Zeitüberschreitung",
                    _ => $"Verbindung unterbrochen ({socket.SocketErrorCode})",
                };
        }
        return e switch
        {
            TimeoutException => e.Message, // von uns
            AuthenticationException => "Verschlüsselte Verbindung (TLS) nicht möglich",
            _ => "Verbindung unterbrochen",
        };
    }

    private async Task<string> ConnectOnceAsync()
    {
        ResetConnection();
        await using var transport = await IrcTransport.ConnectAsync(_options, _stop.Token);
        using var connection = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        _transport = transport;
        _lastReceived = Environment.TickCount64;
        var helpers = Task.WhenAll(SendLoopAsync(transport, _outgoing.Reader, connection.Token), WatchdogAsync(transport, connection));
        try
        {
            await RegisterAsync();
            while (await transport.ReadLineAsync(connection.Token) is { } line)
            {
                Interlocked.Exchange(ref _lastReceived, Environment.TickCount64);
                Interlocked.Increment(ref _receivedLines);
                if (IrcMessage.TryParse(line, out var message)) await ReceiveAsync(message);
            }
            return _errorText ?? "Verbindung vom Server getrennt";
        }
        catch (OperationCanceledException) when (!_stop.IsCancellationRequested)
        {
            return "Zeitüberschreitung";
        }
        finally
        {
            _transport = null;
            await connection.CancelAsync();
            await helpers;
            FailPendingHistory();
            EndInquiries();
            foreach (var channel in _channels.Values.Where(c => c.Joined))
            {
                channel.Joined = false;
                channel.Members = channel.Members.Clear();
                _emit(new ChannelChanged(channel));
            }
        }
    }

    private void ResetConnection()
    {
        _outgoing = NewQueue();
        Features = new();
        _enabled.Clear();
        _offered.Clear();
        _batches.Clear();
        _sasl = null;
        _listTyped = _registered = _joined = _capabilitiesDone = _nickTaken = false;
        _pendingRequests = 0;
        _errorText = null;
        Nick = _options.Nick;
    }

    private void SetState(StateChanged state)
    {
        State = state.State;
        _emit(state);
    }

    // Kurze Stöße sofort, danach gebremst, damit der Server uns nicht wegen Flutens trennt.
    private async Task SendLoopAsync(IrcTransport transport, ChannelReader<string> queue, CancellationToken cancel)
    {
        const double burst = 8;
        var perSecond = _options.LinesPerSecond;
        var tokens = burst;
        var last = Environment.TickCount64;
        try
        {
            await foreach (var line in queue.ReadAllAsync(cancel))
            {
                if (!IsBouncer)
                {
                    var now = Environment.TickCount64;
                    tokens = Math.Min(burst, tokens + (now - last) / 1000.0 * perSecond);
                    last = now;
                    if (tokens < 1) await Task.Delay(TimeSpan.FromSeconds((1 - tokens) / perSecond), cancel);
                    tokens--;
                }
                await transport.WriteLineAsync(line, cancel);
            }
        }
        catch (Exception e) when (e is OperationCanceledException or IOException or ObjectDisposedException) { }
    }

    private async Task WatchdogAsync(IrcTransport transport, CancellationTokenSource connection)
    {
        try
        {
            while (_checkNow.Wait(0)) { }
            while (true)
            {
                var idle = TimeSpan.FromMilliseconds(Environment.TickCount64 - Interlocked.Read(ref _lastReceived));
                var asked = false;
                if (idle < _options.PingAfter)
                {
                    asked = await _checkNow.WaitAsync(_options.PingAfter - idle + TimeSpan.FromMilliseconds(20), connection.Token);
                    if (!asked) continue;
                }
                var before = Interlocked.Read(ref _receivedLines); // die Uhr wäre für schnelle Antworten zu grob
                await transport.WriteLineAsync("PING :client", connection.Token);
                await Task.Delay(asked ? _options.CheckTimeout : _options.PingTimeout, connection.Token);
                if (Interlocked.Read(ref _receivedLines) != before) continue;
                await connection.CancelAsync();
                return;
            }
        }
        catch (Exception e) when (e is OperationCanceledException or IOException or ObjectDisposedException) { }
    }

    private Task SendNowAsync(string command, params string[] parameters) =>
        _transport?.WriteLineAsync(new IrcMessage(command, parameters).ToString(), _stop.Token) ?? Task.CompletedTask;

    private static Channel<string> NewQueue() => Channel.CreateUnbounded<string>(new() { SingleReader = true });

    // ---- Senden ----

    /// <summary>Reiht eine Zeile ein. Falsch, wenn gerade keine Verbindung besteht.</summary>
    public bool Send(IrcMessage message)
    {
        Interlocked.Exchange(ref _lastSent, Environment.TickCount64);
        return State == ConnectionState.Connected && _outgoing.Writer.TryWrite(message.ToString());
    }

    public bool Send(string command, params string[] parameters) => Send(new IrcMessage(command, parameters));

    /// <summary>Rohe Eingabe des Nutzers (/quote).</summary>
    public bool SendRaw(string line)
    {
        if (!IrcMessage.TryParse(line, out var message)) return false;
        if (message.Command.Equals("LIST", StringComparison.OrdinalIgnoreCase)) _listTyped = true;
        return Send(message);
    }

    public bool SendText(string target, string text, TextKind kind = TextKind.Message, string? replyTo = null)
    {
        if (State != ConnectionState.Connected) return false;
        var command = kind == TextKind.Notice ? "NOTICE" : "PRIVMSG";
        // Der Server stellt unseren Absender voran: 11 Zeichen Name, 63 Host.
        var room = 512 - 2 - $":{Nick}!".Length - 11 - 1 - 63 - $" {command} {target} :".Length - (kind == TextKind.Action ? 9 : 0);
        var tags = replyTo is null || !CanReply ? null : new Dictionary<string, string> { ["+draft/reply"] = replyTo };
        foreach (var part in MessageSplitter.Split(text, room))
        {
            var body = kind == TextKind.Action ? $"\u0001ACTION {part}\u0001" : part;
            var message = tags is null ? new IrcMessage(command, target, body) : new IrcMessage(command, target, body) { Tags = tags };
            if (!Send(message)) return false;
            tags = null;
            // Ohne echo-message erfahren wir nicht mehr davon.
            if (!HasCapability("echo-message"))
                _emit(new TextReceived(target, new(Nick), DateTime.UtcNow, kind, part, Own: true));
        }
        return true;
    }

    public bool SendReaction(string target, string msgId, string emoji, bool add) => CanReply && Send(new IrcMessage("TAGMSG", target)
    {
        Tags = new Dictionary<string, string> { [add ? "+draft/react" : "+draft/unreact"] = emoji, ["+draft/reply"] = msgId },
    });

    public bool Join(string channel, string key = "")
    {
        _wanted[channel] = key;
        return key.Length > 0 ? Send("JOIN", channel, key) : Send("JOIN", channel);
    }

    public bool Part(string channel, string reason = "")
    {
        ForgetWanted(channel);
        return Send("PART", channel, reason);
    }

    public void MarkRead(string target, DateTime time)
    {
        if (HasCapability("draft/read-marker")) Send("MARKREAD", target, "timestamp=" + FormatTime(time));
    }

    private void ForgetWanted(string channel)
    {
        foreach (var name in _wanted.Keys.Where(k => Names.Equals(k, channel))) _wanted.TryRemove(name, out _);
    }

    internal static string FormatTime(DateTime time) =>
        time.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    private static DateTime ParseTime(string? text) =>
        DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var time)
            ? time : DateTime.UtcNow;
}
