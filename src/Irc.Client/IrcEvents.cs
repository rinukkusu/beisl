using Irc.Protocol;

namespace Irc.Client;

public enum ConnectionState { Disconnected, Connecting, Connected, Waiting, Failed }
public enum TextKind { Message, Action, Notice }
public enum ActivityKind { Join, Part, Quit, Kick, Nick, Topic, Mode }

public abstract record IrcEvent;

public sealed record StateChanged(ConnectionState State, string? Detail = null, DateTime? RetryAt = null,
    string? UntrustedFingerprint = null) : IrcEvent;

/// <summary>Etwas, das zeitlich in einen Verlauf gehört.</summary>
public abstract record TimelineEvent(string Target, IrcSource From, DateTime Time) : IrcEvent
{
    /// <summary>Von einem Bouncer nachgereicht, also womöglich schon bekannt.</summary>
    public bool Replayed { get; init; }
}

public sealed record TextReceived(string Target, IrcSource From, DateTime Time, TextKind Kind, string Text, bool Own,
    string? MsgId = null, string? ReplyTo = null) : TimelineEvent(Target, From, Time);

public sealed record ReactionReceived(string Target, IrcSource From, DateTime Time, string MsgId, string Emoji, bool Added)
    : TimelineEvent(Target, From, Time);

/// <param name="Subject">Neuer Nick, neues Thema, geänderte Modi oder die gekickte Person.</param>
public sealed record ActivityReceived(string Target, IrcSource From, DateTime Time, ActivityKind Kind, string Subject,
    string Reason, string? MsgId = null) : TimelineEvent(Target, From, Time);

/// <summary>Mitglieder, Thema oder Beitritt haben sich geändert.</summary>
public sealed record ChannelChanged(IrcChannel Channel) : IrcEvent;
public sealed record ChannelJoined(IrcChannel Channel) : IrcEvent;
public sealed record ChannelParted(string Name) : IrcEvent;
public sealed record OwnNickChanged(string Nick) : IrcEvent;
/// <summary>Jemand heißt jetzt anders; für offene private Gespräche.</summary>
public sealed record PeerRenamed(string OldNick, string NewNick) : IrcEvent;

/// <param name="Target">Channel oder Nick, um den es geht, falls bekannt.</param>
/// <param name="Reply">Antwort auf eine Eingabe, gehört also ins aktive Fenster.</param>
public sealed record ServerText(string Text, string? Target = null, bool Error = false, bool Reply = false) : IrcEvent;

public sealed record ReadMarkerReceived(string Target, DateTime Time) : IrcEvent;
/// <param name="Attributes">Null, wenn das Netzwerk entfernt wurde.</param>
public sealed record BouncerNetworkChanged(string Id, IReadOnlyDictionary<string, string>? Attributes) : IrcEvent;
