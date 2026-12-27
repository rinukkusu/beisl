using System.Collections.Immutable;
using Irc.Protocol;

namespace Irc.Client;

// Verarbeitung eingehender Zeilen
public sealed partial class IrcSession
{
    private long _lastCtcpReply;

    private async Task ReceiveAsync(IrcMessage message)
    {
        if (CollectInBatch(message) || CollectForInquiry(message)) return;
        var from = message.Source ?? new IrcSource("");
        var time = ParseTime(message.Tag("time"));

        switch (message.Command)
        {
            case "PING": await SendNowAsync("PONG", message.Last); break;
            case "PONG": break;
            case "CAP": await OnCapabilityAsync(message); break;
            case "AUTHENTICATE": await OnAuthenticateAsync(message); break;
            case "903" or "902" or "904" or "905" or "906": await OnSaslResultAsync(message); break;
            case "464" when !_registered: throw new FatalIrcException($"Anmeldung fehlgeschlagen: {message.Last}");
            case "900" or "901" or "907" or "908": break;
            case "BATCH": await OnBatchAsync(message); break;
            case "ERROR": _errorText = message.Last; break;

            case "001":
                _registered = true;
                Nick = message[0];
                _emit(new OwnNickChanged(Nick));
                break;
            case "005":
                Features.Apply(message);
                break;
            case "376" or "422": OnWelcomeFinished(); break;
            case "432" or "433" or "436" or "437": await OnNickRejectedAsync(message); break;

            case "PRIVMSG" or "NOTICE" or "TAGMSG":
                foreach (var e in ToTimeline(message)) _emit(_replaying ? e with { Replayed = true } : e);
                if (!_replaying) AnswerCtcp(message, from);
                break;

            case "JOIN": OnJoin(message, from, time); break;
            case "PART": OnLeave(message[0], from, from.Nick, ActivityKind.Part, "", message[1], time); break;
            case "KICK": OnLeave(message[0], from, message[1], ActivityKind.Kick, message[1], message[2], time); break;
            case "QUIT":
                foreach (var channel in ChannelsWith(from.Nick)) OnLeave(channel.Name, from, from.Nick, ActivityKind.Quit, "", message[0], time);
                ReclaimNick(from.Nick);
                break;
            case "NICK": OnNick(message, from, time); break;
            case "MODE" when Features.IsChannel(message[0]): OnMode(message, from, time); break;
            case "TOPIC" when FindChannel(message[0]) is { } channel:
                channel.Topic = message[1];
                _emit(new ActivityReceived(channel.Name, from, time, ActivityKind.Topic, message[1], ""));
                _emit(new ChannelChanged(channel));
                break;
            case "332" when FindChannel(message[1]) is { } channel: channel.Topic = message[2]; _emit(new ChannelChanged(channel)); break;
            case "331" when FindChannel(message[1]) is { } channel: channel.Topic = ""; _emit(new ChannelChanged(channel)); break;
            case "333" or "329": break;
            case "353" when FindChannel(message[2]) is { } channel: AddNames(channel, message.Last); break;
            case "366" when FindChannel(message[1]) is { PendingNames: { } names } channel:
                channel.Members = names.ToImmutable();
                channel.PendingNames = null;
                _emit(new ChannelChanged(channel));
                break;

            case "AWAY": UpdateMember(from.Nick, m => m with { Away = message.Parameters.Count > 0 }); break;
            case "ACCOUNT": UpdateMember(from.Nick, m => m with { Account = message[0] == "*" ? null : message[0] }); break;
            case "CHGHOST" or "SETNAME": break;
            case "INVITE" when IsMe(message[0]): _emit(new ServerText($"{from.Nick} lädt dich nach {message[1]} ein", Reply: true)); break;

            case "MARKREAD" when message[1].StartsWith("timestamp="): _emit(new ReadMarkerReceived(message[0], ParseTime(message[1][10..]))); break;
            case "MARKREAD": break;
            case "BOUNCER" when message[0] == "NETWORK":
                _emit(new BouncerNetworkChanged(message[1], message[2] == "*" ? null : IrcMessage.ParseTags(message[2])));
                break;
            case "BOUNCER": break;

            case "FAIL" or "WARN" or "NOTE":
                if (message.Command == "FAIL" && message[0] == "CHATHISTORY" && FailHistory(message)) break;
                _emit(new ServerText(message.Last, message.Parameters.Skip(2).FirstOrDefault(Features.IsChannel), message.Command == "FAIL", Reply: true));
                break;
            // Tausende Zeilen, nach denen ein anderes Gerät hinter demselben Bouncer gefragt hat.
            case "321" or "322" or "323" when SharesConnection && !_listTyped: break;
            default: OnNumeric(message); break;
        }
    }

    private void OnNumeric(IrcMessage message)
    {
        if (!int.TryParse(message.Command, out var number)) return;
        var target = message.Parameters.Skip(1).FirstOrDefault(Features.IsChannel);
        var text = string.Join(' ', message.Parameters.Skip(1));
        // In WHOIS steht der Channel für einen Ort, an dem die Person ist, nicht für das Fenster.
        if (number == 319 || !MayHaveAsked) target = null;
        // 4xx/5xx sind Fehler, 3xx sind Antworten auf WHOIS, LIST und Ähnliches.
        _emit(new ServerText(text, target, Error: number is >= 400 and < 600,
            Reply: MayHaveAsked && number is 301 or (>= 305 and < 372) or >= 400 or 671));
    }

    /// <summary>Text und Reaktionen, live oder aus dem Verlauf des Servers.</summary>
    private IEnumerable<TimelineEvent> ToTimeline(IrcMessage message)
    {
        var from = message.Source ?? new IrcSource("");
        var own = IsMe(from.Nick);
        var target = Features.StripStatus(message[0]);
        // Private Nachrichten gehören zum Gegenüber, Server-Hinweise zum Server.
        if (!Features.IsChannel(target)) target = own && !IsMe(target) ? target : from.Host is null && from.User is null ? "" : from.Nick;
        var time = ParseTime(message.Tag("time"));
        var replyTo = message.Tag("+draft/reply") ?? message.Tag("+reply");

        if (message.Command == "TAGMSG")
        {
            if (string.IsNullOrEmpty(replyTo)) yield break;
            if (message.Tag("+draft/react") is { Length: > 0 and <= 64 } added) yield return new ReactionReceived(target, from, time, replyTo, added, true);
            if (message.Tag("+draft/unreact") is { Length: > 0 } removed) yield return new ReactionReceived(target, from, time, replyTo, removed, false);
            yield break;
        }

        var text = message.Last;
        var kind = message.Command == "NOTICE" ? TextKind.Notice : TextKind.Message;
        if (text.StartsWith('\u0001'))
        {
            var ctcp = text.Trim('\u0001');
            if (!ctcp.StartsWith("ACTION ", StringComparison.OrdinalIgnoreCase)) yield break;
            (kind, text) = (TextKind.Action, ctcp[7..]);
        }
        yield return new TextReceived(target, from, time, kind, text, own, message.Tag("msgid"), string.IsNullOrEmpty(replyTo) ? null : replyTo);
    }

    private void AnswerCtcp(IrcMessage message, IrcSource from)
    {
        if (message.Command != "PRIVMSG" || !message.Last.StartsWith('\u0001') || !IsMe(message[0]) || IsMe(from.Nick)) return;
        var request = message.Last.Trim('\u0001').Split(' ', 2);
        var reply = request[0].ToUpperInvariant() switch
        {
            "VERSION" => "VERSION Beisl",
            "PING" when request.Length > 1 && request[1].Length <= 64 => "PING " + request[1],
            _ => null,
        };
        // Höchstens alle paar Sekunden, sonst könnten andere uns zum Fluten bringen.
        if (reply is null || Environment.TickCount64 - _lastCtcpReply < 5000) return;
        _lastCtcpReply = Environment.TickCount64;
        Send("NOTICE", from.Nick, $"\u0001{reply}\u0001");
    }

    private IEnumerable<IrcChannel> ChannelsWith(string nick)
    {
        var key = Names.Fold(nick);
        return _channels.Values.Where(c => c.Members.ContainsKey(key));
    }

    private void OnJoin(IrcMessage message, IrcSource from, DateTime time)
    {
        var name = message[0];
        var account = message.Parameters.Count > 1 && message[1] != "*" ? message[1] : null;
        if (IsMe(from.Nick))
        {
            var channel = _channels.GetOrAdd(Names.Fold(name), _ => new IrcChannel(name));
            channel.Name = name;
            channel.Joined = true;
            channel.Members = ImmutableDictionary<string, ChannelMember>.Empty.Add(Names.Fold(from.Nick), new(from.Nick, Account: account));
            _emit(new ChannelJoined(channel));
        }
        else if (FindChannel(name) is { } channel)
        {
            channel.Members = channel.Members.SetItem(Names.Fold(from.Nick), new(from.Nick, Account: account));
            _emit(new ActivityReceived(channel.Name, from, time, ActivityKind.Join, "", ""));
            _emit(new ChannelChanged(channel));
        }
    }

    private void OnLeave(string channelName, IrcSource from, string who, ActivityKind kind, string subject, string reason, DateTime time)
    {
        if (FindChannel(channelName) is not { } channel) return;
        if (IsMe(who) && kind != ActivityKind.Quit)
        {
            channel.Joined = false;
            channel.Members = channel.Members.Clear();
            if (kind == ActivityKind.Kick) _emit(new ActivityReceived(channel.Name, from, time, kind, subject, reason));
            else
            {
                ForgetWanted(channel.Name);
                _emit(new ChannelParted(channel.Name));
            }
        }
        else
        {
            channel.Members = channel.Members.Remove(Names.Fold(who));
            _emit(new ActivityReceived(channel.Name, from, time, kind, subject, reason));
        }
        _emit(new ChannelChanged(channel));
    }

    private void OnNick(IrcMessage message, IrcSource from, DateTime time)
    {
        var (oldKey, renamed) = (Names.Fold(from.Nick), message[0]);
        var own = IsMe(from.Nick);
        if (own)
        {
            Nick = renamed;
            _nickTaken = false; // zurückgeholt oder selbst umbenannt
            _emit(new OwnNickChanged(renamed));
        }
        else ReclaimNick(from.Nick);
        foreach (var channel in ChannelsWith(from.Nick).ToList())
        {
            var member = channel.Members[oldKey] with { Nick = renamed };
            channel.Members = channel.Members.Remove(oldKey).SetItem(Names.Fold(renamed), member);
            _emit(new ActivityReceived(channel.Name, from, time, ActivityKind.Nick, renamed, ""));
            _emit(new ChannelChanged(channel));
        }
        if (!own) _emit(new PeerRenamed(from.Nick, renamed));
    }

    private void OnMode(IrcMessage message, IrcSource from, DateTime time)
    {
        if (FindChannel(message[0]) is not { } channel) return;
        var changes = message.Parameters.Skip(1).ToList();
        foreach (var (added, mode, nick) in Features.ParseModes(changes))
        {
            var rank = Features.PrefixModes.IndexOf(mode);
            if (rank < 0 || nick is null || !channel.Members.TryGetValue(Names.Fold(nick), out var member)) continue;
            var symbol = Features.PrefixSymbols[rank];
            var symbols = member.Prefixes.Where(c => c != symbol).Concat(added ? [symbol] : [])
                .OrderBy(c => Features.PrefixSymbols.IndexOf(c));
            channel.Members = channel.Members.SetItem(Names.Fold(nick), member with { Prefixes = string.Concat(symbols) });
        }
        _emit(new ActivityReceived(channel.Name, from, time, ActivityKind.Mode, string.Join(' ', changes), ""));
        _emit(new ChannelChanged(channel));
    }

    private void AddNames(IrcChannel channel, string list)
    {
        channel.PendingNames ??= ImmutableDictionary.CreateBuilder<string, ChannelMember>();
        foreach (var entry in list.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var start = 0;
            while (start < entry.Length && Features.PrefixSymbols.Contains(entry[start])) start++;
            var nick = IrcSource.Parse(entry[start..]).Nick;
            if (nick.Length == 0) continue;
            var known = channel.Members.GetValueOrDefault(Names.Fold(nick));
            channel.PendingNames[Names.Fold(nick)] = new(nick, entry[..start], known?.Away ?? false, known?.Account);
        }
    }

    private void UpdateMember(string nick, Func<ChannelMember, ChannelMember> change)
    {
        var key = Names.Fold(nick);
        foreach (var channel in ChannelsWith(nick).ToList())
        {
            channel.Members = channel.Members.SetItem(key, change(channel.Members[key]));
            _emit(new ChannelChanged(channel));
        }
    }
}
