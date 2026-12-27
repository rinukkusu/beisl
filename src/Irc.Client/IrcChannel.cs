using System.Collections.Immutable;

namespace Irc.Client;

/// <param name="Prefixes">Statuszeichen, höchstes zuerst, z. B. "@+".</param>
public sealed record ChannelMember(string Nick, string Prefixes = "", bool Away = false, string? Account = null);

/// <summary>Wird nur von der Sitzung geändert; Lesen ist von jedem Thread aus sicher.</summary>
public sealed class IrcChannel(string name)
{
    private volatile ImmutableDictionary<string, ChannelMember> _members = ImmutableDictionary<string, ChannelMember>.Empty;

    public string Name { get; internal set; } = name;
    public string Topic { get; internal set; } = "";
    public bool Joined { get; internal set; }
    /// <summary>Schlüssel ist der vereinheitlichte Nick.</summary>
    public ImmutableDictionary<string, ChannelMember> Members { get => _members; internal set => _members = value; }
    internal ImmutableDictionary<string, ChannelMember>.Builder? PendingNames { get; set; }
}
