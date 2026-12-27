namespace Irc.Storage;

// Die Zahlen stehen in der Datenbank, also nur hinten ergänzen.
public enum MessageKind { Message, Action, Notice, Join, Part, Quit, Kick, Nick, Topic, Mode, Info, Error }
public enum BufferKind { Server, Channel, Query }
public enum NotifyLevel { Default, All, Mute }

public sealed record Reaction(string Emoji, IReadOnlyList<string> Nicks);

public sealed record ChatMessage(long Id, DateTime Time, MessageKind Kind, string Nick, string Text)
{
    /// <summary>Kennung des Servers, nötig für Antworten und Reaktionen.</summary>
    public string? MsgId { get; init; }
    public string? ReplyTo { get; init; }
    public bool Own { get; init; }
    public bool Highlight { get; init; }

    /// <summary>Die Nachricht, auf die geantwortet wird, falls wir sie haben.</summary>
    public string? ReplyNick { get; init; }
    public string? ReplyText { get; init; }
    public IReadOnlyList<Reaction> Reactions { get; init; } = [];

    public bool IsText => Kind is MessageKind.Message or MessageKind.Action or MessageKind.Notice;
    public bool IsEvent => !IsText;

    public bool SameAs(ChatMessage other) => (this with { Reactions = [] }).Equals(other with { Reactions = [] })
        && Reactions.Count == other.Reactions.Count
        && Reactions.Zip(other.Reactions).All(p => p.First.Emoji == p.Second.Emoji && p.First.Nicks.SequenceEqual(p.Second.Nicks));
}

public sealed record NetworkRecord
{
    public long Id { get; init; }
    public string Name { get; init; } = "";
    public string Host { get; init; } = "";
    public int Port { get; init; } = 6697;
    public bool Tls { get; init; } = true;
    public string? TrustedFingerprint { get; init; }
    public string Nick { get; init; } = "";
    public string? UserName { get; init; }
    public string? RealName { get; init; }
    public string? SaslUser { get; init; }
    public bool AutoConnect { get; init; } = true;
    /// <summary>Gesetzt bei Netzwerken, die ein Bouncer bereitstellt.</summary>
    public long? ParentId { get; init; }
    public string? BouncerNetworkId { get; init; }
}

public sealed record BufferRecord(long Id, long NetworkId, BufferKind Kind, string Name)
{
    public string ChannelKey { get; init; } = "";
    public bool AutoJoin { get; init; }
    public DateTime ReadTime { get; init; }
    public NotifyLevel Notify { get; init; }
}

public sealed record SearchHit(long BufferId, ChatMessage Message);
