using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using AndroidX.Core.App;
using App.Core;

namespace App.Host.Mobile;

/// <summary>Hält die App am Leben, solange Verbindungen bestehen. Android verlangt dafür eine sichtbare Benachrichtigung.</summary>
[Service(Exported = false, ForegroundServiceType = ForegroundService.TypeSpecialUse)]
[Property(PackageManager.PropertySpecialUseFgsSubtype, Value = "Keeps the connection to IRC servers open to receive messages")]
public sealed class ConnectionService : Service
{
    public const string Channel = "connection";
    internal const string ReconnectAction = "reconnect";
    private const string QuitAction = "quit";
    private const int NotificationId = 1;

    private string _text = "";
    private AndroidDevice _device = null!;

    internal static ConnectionService? Current { get; private set; }

    public override IBinder? OnBind(Intent? intent) => null;

    public override void OnCreate()
    {
        base.OnCreate();
        _device = IPlatformApplication.Current!.Services.GetRequiredService<AndroidDevice>();
        Current = this;
    }

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        if (intent?.Action == QuitAction)
        {
            _device.Quit();
            return StartCommandResult.NotSticky;
        }
        // Ohne intent hat Android die App beendet und den Dienst neu gestartet: wieder verbinden. Ebenso nach einem Update.
        if (intent is null || intent.Action == ReconnectAction) IPlatformApplication.Current!.Services.GetRequiredService<ChatService>().Start();
        _text = _device.ConnectionText ?? "Verbindet …";
        try
        {
            ServiceCompat.StartForeground(this, NotificationId, Build(), OperatingSystem.IsAndroidVersionAtLeast(34) ? (int)ForegroundService.TypeSpecialUse : 0);
        }
        catch (Java.Lang.IllegalStateException) // aus dem Hintergrund nicht erlaubt
        {
            StopSelf();
            return StartCommandResult.NotSticky;
        }
        return StartCommandResult.Sticky;
    }

    public override void OnDestroy()
    {
        Current = null;
        base.OnDestroy();
    }

    internal void Update(string text)
    {
        if (text == _text) return;
        _text = text;
        ((NotificationManager)GetSystemService(NotificationService)!).Notify(NotificationId, Build());
    }

    private Notification Build() => new NotificationCompat.Builder(this, Channel)
        .SetSmallIcon(Resource.Drawable.ic_notification)!
        .SetContentTitle("Beisl")!
        .SetContentText(_text)!
        .SetOngoing(true)!
        .SetSilent(true)!
        .SetShowWhen(false)!
        .SetContentIntent(_device.OpenApp())!
        .AddAction(0, "Trennen und beenden", PendingIntent.GetService(this, 0, new Intent(this, typeof(ConnectionService)).SetAction(QuitAction), PendingIntentFlags.Immutable))!
        .Build()!;
}
