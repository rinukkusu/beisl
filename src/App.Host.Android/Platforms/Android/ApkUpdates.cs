using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Net;
using Android.Widget;
using App.Core;
using Application = Android.App.Application;

namespace App.Host.Mobile;

/// <summary>Updates aus dem GitHub-Release. Android nimmt sie nur mit demselben Signaturschlüssel an.</summary>
public sealed class ApkUpdates : IUpdatePackages
{
    private readonly Context _context = Application.Context;
    private readonly ApkDownload _download;

    private ApkUpdates(string url) => _download = new(url, Path.Combine(FileSystem.CacheDirectory, "updates"), Updater.Version);

    /// <returns>Null, wenn die App ohne Update-Adresse gebaut wurde.</returns>
    public static ApkUpdates? Create() => Updater.IsSecure(Updater.Url) ? new(Updater.Url!) : null;

    public bool NeedsExit => false; // beendet Android selbst
    public bool IsMetered => ((ConnectivityManager)_context.GetSystemService(Context.ConnectivityService)!).IsActiveNetworkMetered;

    public Task<string?> FindAsync(CancellationToken cancel) => _download.FindAsync(cancel);
    public Task DownloadAsync(CancellationToken cancel) => _download.DownloadAsync(cancel);

    public Task ApplyAsync() => Task.Run(() =>
    {
        var installer = _context.PackageManager!.PackageInstaller;
        using var options = new PackageInstaller.SessionParams(PackageInstallMode.FullInstall);
        options.SetAppPackageName(_context.PackageName);
        if (OperatingSystem.IsAndroidVersionAtLeast(31)) options.SetRequireUserAction((int)PackageInstallUserAction.NotRequired);
        var id = installer.CreateSession(options);
        using var session = installer.OpenSession(id);
        using (var source = File.OpenRead(_download.File))
        using (var target = session.OpenWrite("beisl", 0, source.Length))
        {
            source.CopyTo(target);
            session.Fsync(target);
        }
        // Android trägt das Ergebnis ein, darum veränderbar. Das Ziel steht fest.
        var flags = PendingIntentFlags.UpdateCurrent | (OperatingSystem.IsAndroidVersionAtLeast(31) ? PendingIntentFlags.Mutable : 0);
        session.Commit(PendingIntent.GetBroadcast(_context, id, new Intent(_context, typeof(InstallReceiver)), flags)!.IntentSender);
    });
}

/// <summary>Hört vom Installer, ob er noch eine Zustimmung braucht oder gescheitert ist.</summary>
[BroadcastReceiver(Exported = false)]
public sealed class InstallReceiver : BroadcastReceiver
{
    public override void OnReceive(Context? context, Intent? intent)
    {
        var status = (PackageInstallStatus)intent!.GetIntExtra(PackageInstaller.ExtraStatus, (int)PackageInstallStatus.Failure);
        if (status == PackageInstallStatus.PendingUserAction)
        {
#pragma warning disable CA1422 // die neue Fassung gibt es erst ab Android 13
            if (intent.GetParcelableExtra(Intent.ExtraIntent) is Intent confirm) context!.StartActivity(confirm.AddFlags(ActivityFlags.NewTask));
#pragma warning restore CA1422
        }
        else if (status is not (PackageInstallStatus.Success or PackageInstallStatus.FailureAborted))
        {
            var reason = status switch
            {
                PackageInstallStatus.FailureStorage => "Zu wenig Speicherplatz",
                PackageInstallStatus.FailureBlocked => "Android hat es blockiert",
                PackageInstallStatus.FailureConflict => "Es passt nicht zur installierten App",
                _ => "Android hat es abgelehnt",
            };
            Toast.MakeText(context, "Update nicht installiert: " + reason, ToastLength.Long)!.Show();
        }
    }
}

[BroadcastReceiver(Exported = false)]
[IntentFilter([Intent.ActionMyPackageReplaced])]
public sealed class UpdatedReceiver : BroadcastReceiver
{
    public override void OnReceive(Context? context, Intent? intent)
    {
        if (intent?.Action == Intent.ActionMyPackageReplaced) IPlatformApplication.Current!.Services.GetRequiredService<AndroidDevice>().OnUpdated();
    }
}
