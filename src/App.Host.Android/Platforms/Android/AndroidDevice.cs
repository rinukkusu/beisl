using System.Globalization;
using Android;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Provider;
using AndroidX.Core.App;
using AndroidX.Core.Content;
using AndroidX.Core.View;
using App.Core;
using Microsoft.Maui.Platform;
using Color = Microsoft.Maui.Graphics.Color;
using Irc.Client;
using AndroidUri = Android.Net.Uri;
using CurrentActivity = Microsoft.Maui.ApplicationModel.Platform;
using Application = Android.App.Application;

namespace App.Host.Mobile;

/// <summary>Verbindet die App mit Android: Benachrichtigungen, Dienst, Zurück-Taste, Leisten.</summary>
public sealed class AndroidDevice : IDesktop, IMobileDevice
{
    private const string MessageChannel = "messages", UpdateChannel = "updates", BufferExtra = "buffer";
    private const int MaxLines = 6;
    private static readonly TimeSpan RefreshDelay = TimeSpan.FromMilliseconds(300);

    private readonly ChatService _chat;
    private readonly Context _context = Application.Context;
    private readonly NotificationManagerCompat _notifications;
    /// <summary>Gezeigte Zeilen je Fenster, nur auf dem Hauptthread.</summary>
    private readonly Dictionary<long, List<string>> _shown = [];
    private int _refreshQueued;
    private bool _askedToNotify, _quitting;

    public AndroidDevice(ChatService chat)
    {
        _chat = chat;
        _notifications = NotificationManagerCompat.From(_context)!;
        var manager = (NotificationManager)_context.GetSystemService(Context.NotificationService)!;
        manager.CreateNotificationChannel(new(MessageChannel, "Nachrichten", NotificationImportance.High));
        manager.CreateNotificationChannel(new(ConnectionService.Channel, "Verbindung im Hintergrund", NotificationImportance.Low));
        manager.CreateNotificationChannel(new(UpdateChannel, "Updates", NotificationImportance.Default));
        chat.NotificationRequested += Notify;
        chat.Changed += OnChatChanged;
        // Auch wenn das Netz weg ist: Android lässt tote Verbindungen manchmal offen stehen.
        Connectivity.ConnectivityChanged += (_, _) => chat.WakeUp();
    }

    // ---- Fenster ----

    public bool HasTray => false;
    public IMobileDevice Mobile => this;
    public bool IsWindowActive { get; private set; }
    public event Action? WindowActiveChanged;
    public event Action<long>? NotificationClicked;
    public event Action? BackPressed;

    internal void OnBack() => BackPressed?.Invoke();
    public void Minimize() => CurrentActivity.CurrentActivity?.MoveTaskToBack(true);

    internal void SetActive(bool active)
    {
        if (IsWindowActive == active) return;
        IsWindowActive = active;
        // Direkt melden: Ohne Fenster gibt es auch keine Oberfläche, die es weitergibt.
        _chat.SetWindowActive(active);
        if (active) _chat.WakeUp();
        WindowActiveChanged?.Invoke();
        Refresh();
    }

    /// <summary>Auch nach einem Dialog des Systems, der vielleicht etwas erlaubt hat.</summary>
    internal void OnResume() => WindowActiveChanged?.Invoke();

    internal void OnIntent(Intent? intent)
    {
        // Beim Öffnen über die Liste der letzten Apps kommt der alte Klick noch einmal mit.
        if (intent is null || intent.Flags.HasFlag(ActivityFlags.LaunchedFromHistory)) return;
        var id = intent.GetLongExtra(BufferExtra, 0);
        if (_chat.FindBuffer(id) is not { } buffer) return;
        intent.RemoveExtra(BufferExtra);
        _chat.Activate(buffer);
        NotificationClicked?.Invoke(id);
    }

    public void SetBadge(int count) { } // macht der Launcher anhand der Benachrichtigungen

    public void SetTitleBar(bool dark, string background) => MainThread.BeginInvokeOnMainThread(() =>
    {
        if (CurrentActivity.CurrentActivity?.Window is not { } window) return;
        if (Color.TryParse(background, out var color)) window.DecorView.SetBackgroundColor(color.ToPlatform());
        var bars = WindowCompat.GetInsetsController(window, window.DecorView)!;
        // Sonst legt Android einen eigenen, immer hellen Schleier hinter die Knöpfe.
        if (OperatingSystem.IsAndroidVersionAtLeast(29)) window.NavigationBarContrastEnforced = false;
        bars.AppearanceLightStatusBars = bars.AppearanceLightNavigationBars = !dark;
    });

    public void OpenLink(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https") Open(new Intent(Intent.ActionView, AndroidUri.Parse(uri.AbsoluteUri)));
    }

    private void Open(Intent intent)
    {
        try { _context.StartActivity(intent.AddFlags(ActivityFlags.NewTask)); }
        catch (ActivityNotFoundException) { } // kein Browser eingerichtet
    }

    /// <summary>Meldet sich überall ab und beendet die App samt Dienst.</summary>
    public async void Quit()
    {
        if (_quitting) return;
        _quitting = true;
        await Task.WhenAny(Task.Run(async () => await _chat.DisposeAsync()), Task.Delay(3000));
        _notifications.CancelAll();
        _context.StopService(new Intent(_context, typeof(ConnectionService)));
        CurrentActivity.CurrentActivity?.FinishAndRemoveTask();
        Java.Lang.JavaSystem.Exit(0);
    }

    // ---- Dienst ----

    /// <summary>Was die Zeile des Dienstes zeigt; null, wenn er nicht gebraucht wird.</summary>
    internal string? ConnectionText
    {
        get
        {
            var networks = _chat.Networks.Where(n => n.Session is not null).ToList();
            if (_quitting || !_chat.Settings.StayConnected || networks.Count == 0) return null;
            var connected = networks.Where(n => n.IsConnected).Select(n => n.Name).ToList();
            var waiting = networks.Where(n => !n.IsConnected).Select(n => n.Name).ToList();
            return string.Join(". ", new[]
            {
                connected.Count > 0 ? "Verbunden: " + string.Join(", ", connected) : null,
                waiting.Count > 0 ? "Getrennt: " + string.Join(", ", waiting) : null,
            }.OfType<string>());
        }
    }

    private void OnChatChanged()
    {
        if (Interlocked.Exchange(ref _refreshQueued, 1) == 1) return;
        MainThread.BeginInvokeOnMainThread(async () =>
        {
            await Task.Delay(RefreshDelay);
            Interlocked.Exchange(ref _refreshQueued, 0);
            Refresh();
        });
    }

    private void Refresh()
    {
        // Hier oder auf einem anderen Gerät gelesen: Die Benachrichtigung ist erledigt.
        foreach (var id in _shown.Keys.Where(id => _chat.FindBuffer(id) is not { Unread: > 0 }).ToList())
        {
            _shown.Remove(id);
            _notifications.Cancel(Tag(id), 0);
        }
        var text = ConnectionText;
        var service = new Intent(_context, typeof(ConnectionService));
        if (text is null) _context.StopService(service);
        else if (ConnectionService.Current is { } running) running.Update(text);
        // Aus dem Hintergrund darf eine App keinen Dienst starten.
        else if (IsWindowActive) ContextCompat.StartForegroundService(_context, service);
        if (text is not null) AskToNotify();
    }

    // ---- Benachrichtigungen ----

    public bool MayNotify => _notifications.AreNotificationsEnabled();

    /// <summary>Fragt einmal je Start, sobald es ein Netzwerk gibt. Nach zweimal Nein fragt Android nicht mehr.</summary>
    private void AskToNotify()
    {
        if (_askedToNotify || !IsWindowActive || !OperatingSystem.IsAndroidVersionAtLeast(33) || MayNotify) return;
        if (CurrentActivity.CurrentActivity is not { } activity) return;
        _askedToNotify = true;
        ActivityCompat.RequestPermissions(activity, [Manifest.Permission.PostNotifications], 1);
    }

    public void OpenNotificationSettings() =>
        Open(new Intent(Settings.ActionAppNotificationSettings).PutExtra(Settings.ExtraAppPackage, _context.PackageName));

    public void Notify(ChatNotification notification) => MainThread.BeginInvokeOnMainThread(() =>
    {
        if (!MayNotify || _chat.FindBuffer(notification.BufferId) is not { Unread: > 0 } buffer) return;
        if (!_shown.TryGetValue(buffer.Id, out var lines)) _shown[buffer.Id] = lines = [];
        lines.Add(buffer.Kind == Irc.Storage.BufferKind.Query ? notification.Text : $"{notification.Nick}: {notification.Text}");
        if (lines.Count > MaxLines) lines.RemoveAt(0);

        var style = new NotificationCompat.InboxStyle();
        foreach (var line in lines) style.AddLine(line);
        _notifications.Notify(Tag(buffer.Id), 0, new NotificationCompat.Builder(_context, MessageChannel)
            .SetSmallIcon(Resource.Drawable.ic_notification)!
            .SetContentTitle(buffer.Name)!
            .SetContentText(lines[^1])!
            .SetSubText(buffer.Network.Name)!
            .SetStyle(style)!
            .SetNumber(buffer.Unread)!
            .SetCategory(NotificationCompat.CategoryMessage)!
            .SetAutoCancel(true)!
            .SetContentIntent(OpenApp(buffer.Id))!
            .Build()!);
    });

    /// <summary>Android beendet die App beim Aktualisieren und öffnet sie nicht von selbst wieder.</summary>
    internal void OnUpdated()
    {
        if (_chat.Settings.StayConnected && _chat.Networks.Any(n => n.Record.AutoConnect))
            ContextCompat.StartForegroundService(_context, new Intent(_context, typeof(ConnectionService)).SetAction(ConnectionService.ReconnectAction));
        if (IsWindowActive || !MayNotify) return;
        _notifications.Notify(UpdateChannel, 0, new NotificationCompat.Builder(_context, UpdateChannel)
            .SetSmallIcon(Resource.Drawable.ic_notification)!
            .SetContentTitle($"Beisl {Updater.Version} ist installiert")!
            .SetContentText("Antippen zum Öffnen")!
            .SetAutoCancel(true)!
            .SetContentIntent(OpenApp())!
            .Build()!);
    }

    private static string Tag(long bufferId) => "buffer-" + bufferId.ToString(CultureInfo.InvariantCulture);

    /// <summary>Öffnet die App, auf Wunsch gleich in einem Channel.</summary>
    internal PendingIntent OpenApp(long bufferId = 0) => PendingIntent.GetActivity(_context, (int)bufferId,
        new Intent(_context, typeof(MainActivity)).PutExtra(BufferExtra, bufferId).AddFlags(ActivityFlags.SingleTop | ActivityFlags.ClearTop),
        PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent)!;

    // ---- Ruhezustand ----

    public bool MayRunInBackground => ((PowerManager)_context.GetSystemService(Context.PowerService)!).IsIgnoringBatteryOptimizations(_context.PackageName);

    public void AskToRunInBackground() =>
        Open(new Intent(Settings.ActionRequestIgnoreBatteryOptimizations, AndroidUri.Parse("package:" + _context.PackageName)));
}
