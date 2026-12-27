using System.Reflection;
using System.Security.Cryptography;
using Velopack.Exceptions;
using Velopack.Locators;

namespace App.Core;

public enum UpdateStep { Idle, Checking, Available, Downloading, Ready, UpToDate, Failed }

/// <summary>Woher neue Versionen kommen und wie sie eingespielt werden.</summary>
public interface IUpdatePackages
{
    /// <summary>Muss sich die App beenden, damit das Update beginnt?</summary>
    bool NeedsExit { get; }
    /// <summary>Kostet Herunterladen gerade womöglich Geld? Dann nicht ungefragt.</summary>
    bool IsMetered => false;
    /// <returns>Die neue Version oder null, wenn es keine gibt.</returns>
    Task<string?> FindAsync(CancellationToken cancel);
    Task DownloadAsync(CancellationToken cancel);
    Task ApplyAsync();
}

/// <summary>Sucht und lädt neue Versionen. Eingespielt wird erst auf Wunsch, nie mitten im Gespräch.</summary>
/// <param name="packages">Null, wenn sich die App nicht selbst aktualisieren kann.</param>
public sealed class Updater(IUpdatePackages? packages) : IDisposable
{
    private static readonly TimeSpan FirstCheck = TimeSpan.FromSeconds(15), Interval = TimeSpan.FromHours(6);

    private readonly CancellationTokenSource _stop = new();
    private int _busy;

    public Updater() : this(Url) { }

    internal Updater(string? url, IVelopackLocator? locator = null) : this(VelopackUpdates.Create(url, locator)) { }

    /// <summary>Beim Bauen eingetragen, sonst null.</summary>
    public static string? Url { get; } =
        typeof(Updater).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "UpdateUrl")?.Value;

    public static string Version { get; } =
        (typeof(Updater).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0").Split('+')[0];

    /// <summary>Falsch, wenn die App nicht installiert ist oder ohne Update-Adresse gebaut wurde.</summary>
    public bool IsAvailable => packages is not null;
    public bool NeedsExit => packages is { NeedsExit: true };
    public UpdateStep Step { get; private set; }
    public string? NewVersion { get; private set; }
    public event Action? Changed;

    /// <param name="enabled">Wird vor jeder Suche gefragt.</param>
    public void Start(Func<bool> enabled)
    {
        if (packages is not null) _ = RunAsync(enabled);
    }

    private async Task RunAsync(Func<bool> enabled)
    {
        try
        {
            await Task.Delay(FirstCheck, _stop.Token);
            using var timer = new PeriodicTimer(Interval);
            do
            {
                if (enabled()) await CheckAsync(askIfMetered: true);
            }
            while (await timer.WaitForNextTickAsync(_stop.Token));
        }
        catch (OperationCanceledException) { }
    }

    public Task CheckAsync() => CheckAsync(askIfMetered: false);

    internal async Task CheckAsync(bool askIfMetered)
    {
        if (packages is null || Step == UpdateStep.Ready || Interlocked.Exchange(ref _busy, 1) == 1) return;
        try
        {
            Set(UpdateStep.Checking);
            NewVersion = await packages.FindAsync(_stop.Token);
            if (NewVersion is null)
            {
                Set(UpdateStep.UpToDate);
                return;
            }
            if (askIfMetered && packages.IsMetered)
            {
                Set(UpdateStep.Available);
                return;
            }
            Set(UpdateStep.Downloading);
            await packages.DownloadAsync(_stop.Token);
            Set(UpdateStep.Ready);
        }
        catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException or UnauthorizedAccessException
            or System.Text.Json.JsonException or CryptographicException or ChecksumFailedException or AcquireLockFailedException or InvalidOperationException)
        {
            Set(UpdateStep.Failed);
        }
        finally { Interlocked.Exchange(ref _busy, 0); }
    }

    /// <param name="quit">Beendet die App, falls das Update es braucht.</param>
    public async Task ApplyAsync(Action quit)
    {
        if (Step != UpdateStep.Ready) return;
        try { await packages!.ApplyAsync(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Set(UpdateStep.Failed);
            return;
        }
        if (packages.NeedsExit) quit();
    }

    private void Set(UpdateStep step)
    {
        Step = step;
        Changed?.Invoke();
    }

    /// <summary>Die Prüfsummen kommen aus derselben Quelle wie das Update, darum muss die Verbindung selbst sicher sein.</summary>
    public static bool IsSecure(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback));

    public void Dispose() => _stop.Cancel();
}
