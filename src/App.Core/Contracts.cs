namespace App.Core;

/// <summary>Speicher des Betriebssystems für Passwörter. Wirft <see cref="SecretStoreException"/>, wenn er nicht erreichbar ist.</summary>
public interface ISecretStore
{
    string? Get(string key);
    /// <summary>Null löscht den Eintrag.</summary>
    void Set(string key, string? secret);
}

public sealed record ChatNotification(long BufferId, string Title, string Nick, string Text);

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
    /// <param name="background">Hintergrund der Oberfläche als CSS-Farbe, z. B. rgb(22, 24, 29).</param>
    void SetTitleBar(bool dark, string background);
    /// <summary>Kann die App ohne Fenster im Infobereich weiterlaufen?</summary>
    bool HasTray { get; }
    /// <summary>Meldet sich überall ab und beendet die App.</summary>
    void Quit();
    void OpenLink(string url) => Platform.OpenLink(url);
    /// <summary>Nur auf Handys und Tablets vorhanden.</summary>
    IMobileDevice? Mobile => null;
}

/// <summary>Was es nur auf Handys gibt.</summary>
public interface IMobileDevice
{
    /// <summary>Zurück-Taste oder -Geste.</summary>
    event Action? BackPressed;
    /// <summary>Zurück zum Startbildschirm, die App läuft weiter.</summary>
    void Minimize();
    /// <summary>Falsch, wenn das System die Verbindung im Ruhezustand kappen darf.</summary>
    bool MayRunInBackground { get; }
    void AskToRunInBackground();
    bool MayNotify { get; }
    void OpenNotificationSettings();
}
