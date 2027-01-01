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
    /// <summary>Schließen lässt die App im Infobereich weiterlaufen. Hieß bis 0.2.4 CloseToTray und war aus; mit neuem Namen gilt der neue Standard für alle.</summary>
    public bool KeepRunning { get; init; } = true;
    public bool KeepRunningExplained { get; init; }
    /// <summary>Vorschauen verraten fremden Servern die eigene IP, darum nur auf Wunsch.</summary>
    public bool LinkPreviews { get; init; }
    /// <summary>Nur auf dem Handy: auch ohne sichtbare App verbunden bleiben.</summary>
    public bool StayConnected { get; init; } = true;
    /// <summary>Name des Anbieters für Dateien, leer schaltet das Hochladen ab.</summary>
    public string FileHost { get; init; } = "ohw.tf";
    /// <summary>Je Anbieter der selbst erzeugte Schlüssel, unter dem er die eigenen Dateien führt. Wer ihn hat, kann sie auflisten und löschen.</summary>
    public IReadOnlyDictionary<string, string> FileKeys { get; init; } = new Dictionary<string, string>();
    public bool AutoUpdate { get; init; } = true;
}
