namespace App.Core;

public enum ChannelListLayout { Tree, Tabs }
public enum NotifyMode { MentionsAndPrivate, Everything, Nothing }

public sealed record AppSettings
{
    public string Theme { get; init; } = "system";
    public bool Compact { get; init; }
    public ChannelListLayout Layout { get; init; }
    public bool ShowMembers { get; init; } = true;
    public int FontSize { get; init; } = 14;
    /// <summary>Weitere Wörter neben dem eigenen Nick; /…/ ist ein regulärer Ausdruck.</summary>
    public IReadOnlyList<string> HighlightWords { get; init; } = [];
    public NotifyMode Notify { get; init; }
    public bool CloseToTray { get; init; }
    /// <summary>Vorschauen verraten fremden Servern die eigene IP, darum nur auf Wunsch.</summary>
    public bool LinkPreviews { get; init; }
    /// <summary>Nur auf dem Handy: auch ohne sichtbare App verbunden bleiben.</summary>
    public bool StayConnected { get; init; } = true;
    public bool AutoUpdate { get; init; } = true;
}
