using System.Threading.Channels;
using Irc.Protocol;

namespace Irc.Client;

/// <summary>Was der Server über eine Person sagt (WHOIS).</summary>
public sealed record UserInfo(string Nick)
{
    public bool Online { get; init; }
    public string User { get; init; } = "";
    public string Host { get; init; } = "";
    public string RealName { get; init; } = "";
    public string Server { get; init; } = "";
    /// <summary>Konto, mit dem die Person angemeldet ist.</summary>
    public string? Account { get; init; }
    /// <summary>Angemeldet oder als Besitzer des Nicks bestätigt, manche Server nennen kein Konto.</summary>
    public bool Identified { get; init; }
    public string? Away { get; init; }
    public DateTime? OnlineSince { get; init; }
    public TimeSpan? Idle { get; init; }
    /// <summary>Gemeinsame oder öffentliche Channels mit Statuszeichen davor, z. B. "@#raum".</summary>
    public IReadOnlyList<string> Channels { get; init; } = [];
    public bool Encrypted { get; init; }
    public bool IsBot { get; init; }
    /// <summary>Text des Servers für Admins und Dienste, z. B. "is an IRC operator".</summary>
    public string? Role { get; init; }
}

/// <summary>Was der Server selbst über einen Channel sagt.</summary>
/// <param name="Created">Seit wann es ihn gibt. Beginnt neu, sobald er einmal leer war.</param>
/// <param name="Modes">Gesetzte Modi ohne Parameter, z. B. "nt".</param>
public sealed record ChannelInfo(string Name, DateTime? Created, string Modes, string Topic, string? TopicBy, DateTime? TopicAt);

/// <summary>Eine Zeile aus der Channel-Liste des Servers.</summary>
public sealed record ListedChannel(string Name, int Users, string Topic);

/// <param name="Complete">Falsch, wenn die Liste abgebrochen ist oder verweigert wurde.</param>
/// <param name="Error">Begründung des Servers.</param>
public sealed record ChannelList(IReadOnlyList<ListedChannel> Channels, bool Complete, string? Error);

// Auskünfte über Personen und Channels, die nicht im Chat landen
public sealed partial class IrcSession
{
    private enum Step { Ignore, Swallow, Collect, Last }

    private sealed record Inquiry(Func<IrcMessage, Step> Match, ChannelWriter<IrcMessage> Lines);

    private static readonly TimeSpan AnswerTimeout = TimeSpan.FromSeconds(6), Quiet = TimeSpan.FromSeconds(1),
        ListTimeout = TimeSpan.FromSeconds(20); // große Netze schicken ihre Liste in Schüben
    private readonly List<Inquiry> _inquiries = [];
    private readonly SemaphoreSlim _oneService = new(1); // sonst mischen sich zwei Antworten
    private long _lastSent = long.MinValue / 2;
    private volatile bool _listTyped;

    /// <summary>Hinter einem Bouncer hängen oft mehrere Geräte und bekommen auch Antworten, die sie nicht wollten.</summary>
    public bool SharesConnection => _offered.Keys.Any(c => c.StartsWith("znc.in/") || c.StartsWith("soju.im/"));

    /// <summary>Null, wenn der Server nicht antwortet.</summary>
    public async Task<UserInfo?> GetUserInfoAsync(string nick)
    {
        // Der doppelte Nick fragt den Server der Person, nur der kennt die Untätigkeit.
        var lines = await InquireAsync(m => WhoisStep(m, nick), "WHOIS", nick, nick);
        if (lines.Count == 0) return null;
        var info = new UserInfo(nick);
        foreach (var m in lines)
        {
            info = m.Command switch
            {
                "311" => info with { Online = true, Nick = m[1], User = m[2], Host = m[3], RealName = m.Last },
                "312" => info with { Server = m[2] },
                "313" => info with { Role = m.Last },
                "301" => info with { Away = m.Last },
                "317" => info with { Idle = long.TryParse(m[2], out var idle) ? TimeSpan.FromSeconds(idle) : null, OnlineSince = FromUnix(m[3]) },
                "319" => info with { Channels = [.. info.Channels, .. m.Last.Split(' ', StringSplitOptions.RemoveEmptyEntries)] },
                "330" => info with { Account = m[2], Identified = true },
                "307" => info with { Identified = true },
                "335" => info with { IsBot = true },
                "671" => info with { Encrypted = true },
                _ => info,
            };
        }
        return info;
    }

    /// <summary>Null, wenn der Server nicht antwortet.</summary>
    public async Task<ChannelInfo?> GetChannelInfoAsync(string name)
    {
        var modes = InquireAsync(m => ChannelStep(m, name, "324", "329"), "MODE", name);
        var topic = InquireAsync(m => ChannelStep(m, name, "332", "333", "331"), "TOPIC", name);
        List<IrcMessage> lines = [.. await modes, .. await topic];
        if (lines.Count == 0) return null;
        IrcMessage? Find(string number) => lines.Find(m => m.Command == number);
        var by = Find("333");
        return new(name, FromUnix(Find("329")?[2]), Find("324")?[2].TrimStart('+') ?? "", Find("332")?.Last ?? "",
            by is null ? null : IrcSource.Parse(by[2]).Nick, FromUnix(by?[3]));
    }

    /// <summary>Fragt NickServ oder ChanServ. Leer, wenn es den Dienst nicht gibt oder er schweigt.</summary>
    public async Task<IReadOnlyList<string>> AskServiceAsync(string service, string question)
    {
        await _oneService.WaitAsync();
        try
        {
            // Der direkte Befehl taucht auf anderen Geräten hinter demselben Bouncer nicht als Nachricht auf.
            var lines = await InquireAsync(m => ServiceStep(m, service, question), service.ToUpperInvariant(), question.Split(' '));
            if (lines.Exists(m => m.Command == "421"))
                lines = await InquireAsync(m => ServiceStep(m, service, question), "PRIVMSG", service, question);
            return [.. lines.Where(m => m.Command is "NOTICE" or "PRIVMSG").Select(m => m.Last)];
        }
        finally { _oneService.Release(); }
    }

    /// <summary>Alle öffentlichen Channels. In großen Netzen sind das Tausende.</summary>
    /// <param name="progress">Bekommt laufend die Zahl der bisher gelesenen Channels.</param>
    public async Task<ChannelList> GetChannelListAsync(Action<int>? progress = null)
    {
        var lines = await InquireAsync(ListStep, ListTimeout, ListTimeout, progress, "LIST");
        // Geheime Channels nennen manche Server nur "*".
        var channels = lines.Where(m => m.Command == "322" && Features.IsChannel(m[1]))
            .Select(m => new ListedChannel(m[1], int.TryParse(m[2], out var users) ? users : 0, m.Parameters.Count > 3 ? m.Last : ""))
            .DistinctBy(c => Names.Fold(c.Name)).ToList();
        var last = lines.LastOrDefault();
        var refused = last is { Command: not ("321" or "322" or "323") };
        return new(channels, last?.Command == "323", refused ? last!.Last : null);
    }

    private Step ListStep(IrcMessage m) => m.Command switch
    {
        "321" or "322" => Step.Collect,
        "323" or "416" => Step.Last,
        // "Bitte später", "unbekannter Befehl" und Ähnliches nennen den Befehl.
        "263" or "421" or "481" when m[1].Equals("LIST", StringComparison.OrdinalIgnoreCase) => Step.Last,
        _ => Step.Ignore,
    };

    private Step WhoisStep(IrcMessage m, string nick)
    {
        if (!IsNumeric(m) || !Names.Equals(m[1], nick)) return Step.Ignore;
        return m.Command is "318" or "402" ? Step.Last : Step.Collect;
    }

    private Step ChannelStep(IrcMessage m, string name, string first, params string[] last)
    {
        if (!IsNumeric(m) || !Names.Equals(m[1], name)) return Step.Ignore;
        return m.Command == first ? Step.Collect : last.Contains(m.Command) || m.Command[0] == '4' ? Step.Last : Step.Ignore;
    }

    private Step ServiceStep(IrcMessage m, string service, string question)
    {
        if (IsNumeric(m)) return m.Command is "401" or "421" or "440" && Names.Equals(m[1], service) ? Step.Last : Step.Ignore;
        if (m.Command is not ("NOTICE" or "PRIVMSG") || m.Source is not { } from) return Step.Ignore;
        if (IsMe(from.Nick) && Names.Equals(m[0], service) && m.Last == question) return Step.Swallow; // Echo unserer Frage
        if (!Names.Equals(from.Nick, service) || !IsMe(m[0])) return Step.Ignore;
        return m.Last.Contains("End of Info") ? Step.Last : Step.Collect;
    }

    private static bool IsNumeric(IrcMessage m) => m.Command.Length == 3 && char.IsAsciiDigit(m.Command[0]);

    /// <summary>
    /// Sammelt die Antwort, bis sie laut <paramref name="match"/> zu Ende ist. Nicht jeder Server schickt ein Ende,
    /// darum reicht nach der ersten Zeile auch kurze Stille.
    /// </summary>
    private Task<List<IrcMessage>> InquireAsync(Func<IrcMessage, Step> match, string command, params string[] parameters) =>
        InquireAsync(match, AnswerTimeout, Quiet, null, command, parameters);

    private async Task<List<IrcMessage>> InquireAsync(Func<IrcMessage, Step> match, TimeSpan first, TimeSpan quiet, Action<int>? progress,
        string command, params string[] parameters)
    {
        var channel = Channel.CreateUnbounded<IrcMessage>();
        var inquiry = new Inquiry(match, channel.Writer);
        var lines = new List<IrcMessage>();
        lock (_inquiries) _inquiries.Add(inquiry);
        try
        {
            if (!Send(command, parameters)) return lines;
            var wait = first;
            while (await channel.Reader.WaitToReadAsync().AsTask().WaitAsync(wait))
            {
                while (channel.Reader.TryRead(out var line)) lines.Add(line);
                progress?.Invoke(lines.Count);
                wait = quiet;
            }
        }
        catch (TimeoutException) { }
        finally
        {
            lock (_inquiries) _inquiries.Remove(inquiry);
        }
        return lines;
    }

    private bool CollectForInquiry(IrcMessage message)
    {
        if (_replaying) return false;
        lock (_inquiries)
        {
            foreach (var inquiry in _inquiries)
            {
                var step = inquiry.Match(message);
                if (step == Step.Ignore) continue;
                if (step != Step.Swallow) inquiry.Lines.TryWrite(message);
                if (step == Step.Last)
                {
                    inquiry.Lines.TryComplete();
                    _inquiries.Remove(inquiry);
                }
                return true;
            }
        }
        return false;
    }

    private void EndInquiries()
    {
        lock (_inquiries)
        {
            foreach (var inquiry in _inquiries) inquiry.Lines.TryComplete();
            _inquiries.Clear();
        }
    }

    /// <summary>Kann eine Antwort diesem Gerät gelten oder nur einem anderen hinter demselben Bouncer?</summary>
    private bool MayHaveAsked => !SharesConnection || Environment.TickCount64 - Interlocked.Read(ref _lastSent) < 30_000;

    private static DateTime? FromUnix(string? seconds) =>
        long.TryParse(seconds, out var s) && s is > 0 and < 253402300800 ? DateTimeOffset.FromUnixTimeSeconds(s).UtcDateTime : null;
}
