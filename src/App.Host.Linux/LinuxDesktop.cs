using App.Core;
using Photino.NET;

namespace App.Host.Linux;

/// <summary>Fenster und Benachrichtigungen unter Linux. Einen Infobereich gibt es hier nicht.</summary>
public sealed class LinuxDesktop : IDesktop
{
    public const string Title = "Beisl";
    private readonly PhotinoWindow _window;
    private readonly ChatService _chat;
    private bool _quitting, _signedOff;

    public LinuxDesktop(PhotinoWindow window, ChatService chat)
    {
        (_window, _chat) = (window, chat);
        chat.NotificationRequested += Notify;
        window.RegisterFocusInHandler((_, _) => SetActive(true));
        window.RegisterFocusOutHandler((_, _) => SetActive(false));
        window.RegisterWindowClosingHandler((_, _) =>
        {
            if (_signedOff) return false;
            SignOff();
            return true; // erst abmelden, dann schließen
        });
    }

    public bool HasTray => false;
    public bool IsWindowActive { get; private set; } = true;
    public event Action? WindowActiveChanged;
    // libnotify meldet Klicks nicht zurück.
    public event Action<long>? NotificationClicked { add { } remove { } }

    public void Notify(ChatNotification notification) => _window.Invoke(() => _window.SendNotification(notification.Title, notification.Text));
    public void SetBadge(int count) => _window.Invoke(() => _window.SetTitle(count > 0 ? $"({count}) {Title}" : Title));
    public void SetTitleBar(bool dark, string background) { } // bestimmt der Fenstermanager
    public void Quit() => SignOff();

    private async void SignOff()
    {
        if (_quitting) return;
        _quitting = true;
        await Task.WhenAny(Task.Run(async () => await _chat.DisposeAsync()), Task.Delay(3000));
        _signedOff = true;
        _window.Invoke(_window.Close);
    }

    private void SetActive(bool active)
    {
        if (IsWindowActive == active) return;
        IsWindowActive = active;
        WindowActiveChanged?.Invoke();
    }
}
