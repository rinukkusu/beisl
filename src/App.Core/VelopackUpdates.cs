using Velopack;
using Velopack.Locators;
using Velopack.Sources;

namespace App.Core;

/// <summary>Updates für Windows und Linux.</summary>
internal sealed class VelopackUpdates : IUpdatePackages
{
    private readonly UpdateManager _manager;
    private UpdateInfo? _update;

    private VelopackUpdates(UpdateManager manager) => _manager = manager;

    /// <returns>Null, wenn die App nicht installiert ist oder ohne Update-Adresse gebaut wurde.</returns>
    public static VelopackUpdates? Create(string? url, IVelopackLocator? locator)
    {
        if (!Updater.IsSecure(url)) return null;
        IUpdateSource source = url!.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase)
            ? new GithubSource(url, null, prerelease: false) : new SimpleWebSource(url);
        var manager = new UpdateManager(source, null, locator);
        return manager.IsInstalled ? new(manager) : null;
    }

    public bool NeedsExit => true;

    public async Task<string?> FindAsync(CancellationToken cancel)
    {
        _update = await _manager.CheckForUpdatesAsync();
        return _update?.TargetFullRelease.Version.ToString();
    }

    public Task DownloadAsync(CancellationToken cancel) => _manager.DownloadUpdatesAsync(_update!, null, cancel); // prüft auch die Prüfsumme

    /// <summary>Spielt das Update ein, sobald sich die App beendet hat, und startet sie neu.</summary>
    public Task ApplyAsync()
    {
        _manager.WaitExitThenApplyUpdates(null, restart: true, restartArgs: [.. Environment.GetCommandLineArgs().Skip(1)]);
        return Task.CompletedTask;
    }
}
