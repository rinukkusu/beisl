using System.Collections.Concurrent;
using System.Net;
using Irc.Protocol;

namespace Irc.Client;

// Anmeldung: Capabilities, SASL, Nick
public sealed partial class IrcSession
{
    // event-playback: Sonst schickt Ergo Beitritte im Verlauf als Text von "HistServ".
    private static readonly string[] WantedCapabilities =
    [
        "message-tags", "server-time", "batch", "echo-message", "cap-notify", "multi-prefix", "userhost-in-names",
        "away-notify", "account-notify", "account-tag", "extended-join", "chghost", "setname", "standard-replies",
        "draft/chathistory", "draft/event-playback", "draft/read-marker", "soju.im/bouncer-networks", "soju.im/bouncer-networks-notify",
    ];

    private readonly Dictionary<string, string> _offered = [];
    private readonly ConcurrentDictionary<string, bool> _enabled = new();
    private readonly List<string> _saslChallenge = [];
    private Queue<ISaslMechanism> _saslCandidates = new();
    private ISaslMechanism? _sasl;
    private bool _registered, _joined, _capabilitiesDone, _nickTaken;
    private int _pendingRequests;
    private string? _errorText;

    private bool WantsSasl => !string.IsNullOrEmpty(_options.SaslPassword);

    /// <summary>
    /// ZNC kann SASL nur mit einem Zusatzmodul und meldet sonst "sasl=*" oder gar nichts. Es lässt niemanden ohne Passwort herein,
    /// darum ist PASS dort sicher. Andere Server ignorieren PASS womöglich, und wir wären unbemerkt ohne Anmeldung verbunden.
    /// </summary>
    private bool UsesZncLogin => WantsSasl && _offered.GetValueOrDefault("sasl", "*") == "*" && _offered.Keys.Any(c => c.StartsWith("znc.in/"));

    private async Task RegisterAsync()
    {
        await SendNowAsync("CAP", "LS", "302");
        if (!string.IsNullOrEmpty(_options.ServerPassword)) await SendNowAsync("PASS", _options.ServerPassword);
        await SendNowAsync("NICK", Nick);
        await SendNowAsync("USER", OrDefault(_options.UserName, Nick), "0", "*", OrDefault(_options.RealName, Nick));
    }

    private static string OrDefault(string? value, string fallback) => string.IsNullOrWhiteSpace(value) ? fallback : value;

    private async Task OnCapabilityAsync(IrcMessage message)
    {
        switch (message[1].ToUpperInvariant())
        {
            case "LS" or "NEW":
                foreach (var entry in message.Last.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                {
                    var parts = entry.Split('=', 2);
                    _offered[parts[0]] = parts.Length > 1 ? parts[1] : "";
                }
                if (message[2] == "*" && message.Parameters.Count > 3) return; // es folgen weitere Zeilen
                await RequestCapabilitiesAsync();
                break;
            case "ACK":
                foreach (var name in message.Last.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                {
                    if (name[0] == '-') _enabled.TryRemove(name[1..], out _);
                    else _enabled[name] = true;
                }
                _pendingRequests--;
                await ContinueRegistrationAsync();
                break;
            case "NAK":
                _pendingRequests--;
                await ContinueRegistrationAsync();
                break;
            case "DEL":
                foreach (var name in message.Last.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                {
                    _offered.Remove(name);
                    _enabled.TryRemove(name, out _);
                }
                break;
        }
    }

    private async Task RequestCapabilitiesAsync()
    {
        var names = WantedCapabilities.Where(c => _offered.ContainsKey(c) && !HasCapability(c)).ToList();
        if (!_registered && WantsSasl && !UsesZncLogin && _offered.ContainsKey("sasl")) names.Add("sasl");
        foreach (var group in names.Chunk(8)) // hält die Zeilen kurz genug
        {
            _pendingRequests++;
            await SendNowAsync("CAP", "REQ", string.Join(' ', group));
        }
        await ContinueRegistrationAsync();
    }

    private async Task ContinueRegistrationAsync()
    {
        if (_registered || _capabilitiesDone || _pendingRequests > 0) return;
        _capabilitiesDone = true;
        if (!WantsSasl) { await FinishCapabilitiesAsync(); return; }
        var user = OrDefault(_options.SaslUser, _options.Nick);
        if (UsesZncLogin)
        {
            if (!MaySendPassword) throw new FatalIrcException(NeedsTls);
            await SendNowAsync("PASS", $"{user}:{_options.SaslPassword}");
            await FinishCapabilitiesAsync();
            return;
        }
        if (!HasCapability("sasl")) throw new FatalIrcException("Der Server bietet keine Anmeldung per SASL an");

        var offered = _offered.GetValueOrDefault("sasl", "").Split(',', StringSplitOptions.RemoveEmptyEntries);
        _saslCandidates = new();
        if (offered.Contains("SCRAM-SHA-256")) _saslCandidates.Enqueue(new SaslScramSha256(user, _options.SaslPassword!));
        if (offered.Length == 0 || offered.Contains("PLAIN"))
        {
            if (MaySendPassword) _saslCandidates.Enqueue(new SaslPlain(user, _options.SaslPassword!));
            else if (_saslCandidates.Count == 0)
                throw new FatalIrcException(NeedsTls);
        }
        if (!await TryNextSaslAsync()) throw new FatalIrcException("Kein gemeinsames SASL-Verfahren mit dem Server");
    }

    private const string NeedsTls = "Ohne TLS würde das Passwort lesbar übertragen. Bitte TLS einschalten.";

    /// <summary>PLAIN und PASS übertragen das Passwort lesbar.</summary>
    private bool MaySendPassword => _options.Tls || IsLoopback(_options.Host);

    private static bool IsLoopback(string host) =>
        host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || (IPAddress.TryParse(host, out var ip) && IPAddress.IsLoopback(ip));

    private async Task<bool> TryNextSaslAsync()
    {
        _saslChallenge.Clear();
        if (!_saslCandidates.TryDequeue(out _sasl)) return false;
        await SendNowAsync("AUTHENTICATE", _sasl.Name);
        return true;
    }

    private async Task OnAuthenticateAsync(IrcMessage message)
    {
        if (_sasl is null) return;
        if (message[0] != "+") _saslChallenge.Add(message[0]);
        if (message[0].Length == 400) return; // Fortsetzung folgt
        byte[] response;
        try
        {
            response = _sasl.Respond(Convert.FromBase64String(string.Concat(_saslChallenge)));
        }
        catch (Exception e) when (e is SaslException or FormatException)
        {
            throw new FatalIrcException(e.Message);
        }
        _saslChallenge.Clear();
        var text = Convert.ToBase64String(response);
        for (var i = 0; i < text.Length; i += 400) await SendNowAsync("AUTHENTICATE", text[i..Math.Min(i + 400, text.Length)]);
        if (text.Length % 400 == 0) await SendNowAsync("AUTHENTICATE", "+");
    }

    private async Task OnSaslResultAsync(IrcMessage message)
    {
        if (_sasl is null || _registered) return;
        if (message.Command == "903")
        {
            if (!_sasl.IsComplete) throw new FatalIrcException("Der Server hat die Anmeldung ohne Nachweis bestätigt");
            _sasl = null;
            await FinishCapabilitiesAsync();
        }
        else if (!await TryNextSaslAsync())
        {
            throw new FatalIrcException($"Anmeldung fehlgeschlagen: {message.Last}");
        }
    }

    private async Task FinishCapabilitiesAsync()
    {
        if (_options.BouncerNetworkId is { Length: > 0 } network)
        {
            if (!IsBouncer) throw new FatalIrcException("Der Server ist kein Bouncer mit mehreren Netzwerken");
            await SendNowAsync("BOUNCER", "BIND", network);
        }
        await SendNowAsync("CAP", "END");
    }

    private async Task OnNickRejectedAsync(IrcMessage message)
    {
        if (_registered)
        {
            _emit(new ServerText($"{message[1]}: {message.Last}", Error: true, Reply: true));
            return;
        }
        _nickTaken = true;
        Nick = Nick.Length < _options.Nick.Length + 3 ? Nick + "_" : _options.Nick + Random.Shared.Next(100, 10_000);
        await SendNowAsync("NICK", Nick);
    }

    /// <summary>
    /// Nach einem Netzwechsel hält der Server unsere alte Verbindung noch eine Weile und damit auch den Nick.
    /// Sobald sie verschwindet, holen wir ihn zurück.
    /// </summary>
    private void ReclaimNick(string freed)
    {
        if (_nickTaken && Names.Equals(freed, _options.Nick)) Send("NICK", _options.Nick);
    }

    // Nach dem Ende der Begrüßung sind alle Server-Eigenschaften bekannt.
    private void OnWelcomeFinished()
    {
        if (_joined) return;
        _joined = true;
        SetState(new(ConnectionState.Connected));
        // Ein Bouncer ist schon in den richtigen Channels.
        if (IsBouncer) return;
        foreach (var (name, key) in _wanted)
        {
            if (key.Length > 0) Send("JOIN", name, key);
            else Send("JOIN", name);
        }
    }
}
