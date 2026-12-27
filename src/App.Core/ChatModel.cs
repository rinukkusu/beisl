using System.Collections.Immutable;
using Irc.Client;
using Irc.Storage;

namespace App.Core;

/// <summary>Ein Channel, ein privates Gespräch oder die Serverausgabe.</summary>
public sealed class ChatBuffer
{
    internal ChatBuffer(ChatNetwork network, BufferRecord record, BufferLog log) => (Network, Record, Log) = (network, record, log);

    internal BufferRecord Record { get; set; }
    public ChatNetwork Network { get; }
    public BufferLog Log { get; }
    public long Id => Record.Id;
    public string Name => Record.Name;
    public BufferKind Kind => Record.Kind;
    public NotifyLevel Notify => Record.Notify;
    /// <summary>Nur bei Channels, sobald der Server ihn kennt.</summary>
    public IrcChannel? Channel { get; internal set; }
    public bool IsActive => Kind == BufferKind.Channel ? Channel?.Joined == true : Network.IsConnected;
    public int Unread { get; internal set; }
    public int Highlights { get; internal set; }
    /// <summary>Wie viele Nachrichten beim Öffnen ungelesen waren.</summary>
    public int MarkerCount { get; internal set; }
    /// <summary>Erste ungelesene Nachricht beim Öffnen, dort steht die "Neu"-Linie.</summary>
    public long? MarkerId { get; internal set; }
    internal long? FirstUnread { get; set; }
    /// <summary>Angefangene Eingabe.</summary>
    public string Draft { get; set; } = "";
    public List<string> InputHistory { get; } = [];
    internal bool HistoryExhausted { get; set; }
    /// <summary>Wann zuletzt etwas von uns kam, egal von welchem Gerät.</summary>
    internal DateTime LastOwn { get; set; }
}

public sealed class ChatNetwork
{
    internal ChatNetwork(NetworkRecord record) => Record = record;

    public NetworkRecord Record { get; internal set; }
    public long Id => Record.Id;
    public string Name => Record.Name;
    public IrcSession? Session { get; internal set; }
    public StateChanged State { get; internal set; } = new(ConnectionState.Disconnected);
    public bool IsConnected => State.State == ConnectionState.Connected;
    public string Nick => Session?.Nick ?? Record.Nick;
    public ImmutableList<ChatBuffer> Buffers { get; internal set; } = [];
    public ChatBuffer Server => Buffers[0];
    public ChannelDirectory Directory { get; } = new();
    internal HashSet<string> Closing { get; } = [];
    internal HighlightMatcher Matcher { get; set; } = new("", []);
}
