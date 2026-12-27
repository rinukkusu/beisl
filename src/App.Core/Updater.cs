using System.Reflection;
using System.Security.Cryptography;
using Velopack;
using Velopack.Exceptions;
using Velopack.Locators;
using Velopack.Sources;

namespace App.Core;

public enum UpdateStep { Idle, Checking, Downloading, Ready, UpToDate, Failed }

/// <summary>Sucht und lädt neue Versionen. Eingespielt wird erst beim Neustart, nie mitten im Gespräch.</summary>
public sealed class Updater : IDisposable
{
    private static readonly TimeSpan FirstCheck = TimeSpan.FromSeconds(15), Interval = TimeSpan.FromHours(6);

    private readonly UpdateManager? _manager;
    private readonly CancellationTokenSource _stop = new();
    private int _busy;

    public Updater() : this(Metadata("UpdateUrl")) { }

    internal Updater(string? url, IVelopackLocator? locator = null)
    {
        if (!IsSecure(url)) return;
        IUpdateSource source = url!.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase)
            ? new GithubSource(url, null, prerelease: false) : new SimpleWebSource(url);
        var manager = new UpdateManager(source, null, locator);
        if (manager.IsInstalled) _manager = manager;
    }

    public static string Version { get; } =
        (typeof(Updater).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0").Split('+')[0];

    /// <summary>Falsch, wenn die App nicht installiert ist oder ohne Update-Adresse gebaut wurde.</summary>
    public bool IsAvailable => _manager is not null;
    public UpdateStep Step { get; private set; }
    public string? NewVersion { get; private set; }
    public event Action? Changed;

    /// <param name="enabled">Wird vor jeder Suche gefragt.</param>
    public void Start(Func<bool> enabled)
    {
        if (_manager is not null) _ = RunAsync(enabled);
    }

    private async Task RunAsync(Func<bool> enabled)
    {
        try
        {
            await Task.Delay(FirstCheck, _stop.Token);
            using var timer = new PeriodicTimer(Interval);
            do
            {
                if (enabled()) await CheckAsync();
            }
            while (await timer.WaitForNextTickAsync(_stop.Token));
        }
        catch (OperationCanceledException) { }
    }

    public async Task CheckAsync()
    {
        if (_manager is null || Step == UpdateStep.Ready || Interlocked.Exchange(ref _busy, 1) == 1) return;
        try
        {
            Set(UpdateStep.Checking);
            if (await _manager.CheckForUpdatesAsync() is not { } update)
            {
                Set(UpdateStep.UpToDate);
                return;
            }
            NewVersion = update.TargetFullRelease.Version.ToString();
            Set(UpdateStep.Downloading);
            await _manager.DownloadUpdatesAsync(update, null, _stop.Token); // prüft auch die Prüfsumme
            Set(UpdateStep.Ready);
        }
        catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException or UnauthorizedAccessException
            or System.Text.Json.JsonException or CryptographicException or ChecksumFailedException or AcquireLockFailedException or InvalidOperationException)
        {
            Set(UpdateStep.Failed);
        }
        finally { Interlocked.Exchange(ref _busy, 0); }
    }

    /// <summary>Spielt das Update ein, sobald sich die App beendet hat, und startet sie neu.</summary>
    public void ApplyAfterExit()
    {
        if (Step == UpdateStep.Ready) _manager!.WaitExitThenApplyUpdates(null, restart: true, restartArgs: [.. Environment.GetCommandLineArgs().Skip(1)]);
    }

    private void Set(UpdateStep step)
    {
        Step = step;
        Changed?.Invoke();
    }

    /// <summary>Die Prüfsummen kommen aus derselben Quelle wie das Update, darum muss die Verbindung selbst sicher sein.</summary>
    internal static bool IsSecure(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback));

    private static string? Metadata(string key) =>
        typeof(Updater).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == key)?.Value;

    public void Dispose() => _stop.Cancel();
}
