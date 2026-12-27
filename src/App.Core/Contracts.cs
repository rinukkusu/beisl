namespace App.Core;

/// <summary>Speicher des Betriebssystems für Passwörter. Wirft <see cref="SecretStoreException"/>, wenn er nicht erreichbar ist.</summary>
public interface ISecretStore
{
    string? Get(string key);
    /// <summary>Null löscht den Eintrag.</summary>
    void Set(string key, string? secret);
}

public sealed record ChatNotification(long BufferId, string Title, string Text);

/// <summary>Was die Oberfläche vom Fenster des Betriebssystems braucht.</summary>
public interface IDesktop
{
    bool IsWindowActive { get; }
    event Action? WindowActiveChanged;
    /// <summary>Eine Benachrichtigung wurde angeklickt.</summary>
    event Action<long>? NotificationClicked;
    void Notify(ChatNotification notification);
    /// <summary>Zahl im Tray und am Fenster, 0 blendet sie aus.</summary>
    void SetBadge(int count);
    void SetDarkTitleBar(bool dark);
    /// <summary>Kann die App ohne Fenster im Infobereich weiterlaufen?</summary>
    bool HasTray { get; }
    /// <summary>Meldet sich überall ab und beendet die App.</summary>
    void Quit();
}
