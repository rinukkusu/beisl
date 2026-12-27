using System.Net;
using System.Security.Cryptography;
using System.Text.Json;

namespace App.Core;

/// <summary>Sucht im neuesten GitHub-Release nach einer APK und lädt sie. Installieren muss sie Android.</summary>
/// <param name="repository">https://github.com/name/repo</param>
/// <param name="folder">Gehört nur dieser Klasse und wird von ihr geleert.</param>
public sealed class ApkDownload(string repository, string folder, string currentVersion)
{
    private const string AssetName = "Beisl-android.apk";
    private const long MaxBytes = 200 * 1024 * 1024;

    private readonly HttpClient _http = new(new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(15), AutomaticDecompression = DecompressionMethods.All })
    {
        Timeout = TimeSpan.FromMinutes(10),
        DefaultRequestHeaders = { { "User-Agent", "Beisl" }, { "Accept", "application/vnd.github+json, application/octet-stream" } },
    };
    private (string Url, string Sha256)? _asset;

    /// <summary>Die geprüfte Datei, sobald sie geladen ist.</summary>
    public string File { get; } = Path.Combine(folder, "update.apk");

    /// <returns>Die neue Version oder null, wenn es keine gibt.</returns>
    public async Task<string?> FindAsync(CancellationToken cancel)
    {
        var url = repository.TrimEnd('/').Replace("https://github.com/", "https://api.github.com/repos/", StringComparison.OrdinalIgnoreCase) + "/releases/latest";
        using var json = JsonDocument.Parse(await _http.GetStringAsync(url, cancel));
        var name = Text(json.RootElement, "tag_name")?.TrimStart('v');
        _asset = null;
        if (Version.TryParse(name, out var version) && Version.TryParse(currentVersion.Split('-')[0], out var current) && version > current
            && json.RootElement.TryGetProperty("assets", out var assets))
        {
            foreach (var asset in assets.EnumerateArray().Where(a => Text(a, "name") == AssetName))
            {
                if (Text(asset, "browser_download_url") is { } link && Updater.IsSecure(link) && Text(asset, "digest") is { } digest && digest.StartsWith("sha256:", StringComparison.Ordinal))
                    _asset = (link, digest[7..]);
            }
        }
        if (_asset is not null) return name;
        if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); // schon eingespielt
        return null;
    }

    public async Task DownloadAsync(CancellationToken cancel)
    {
        var (url, sha256) = _asset!.Value;
        if (System.IO.File.Exists(File) && await HashAsync(File, cancel) == sha256) return;
        Directory.CreateDirectory(folder);
        var part = File + ".part";
        using (var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancel))
        {
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength > MaxBytes) throw new IOException("Das Update ist zu groß.");
            await using var target = System.IO.File.Create(part);
            await response.Content.CopyToAsync(target, cancel);
        }
        if (await HashAsync(part, cancel) != sha256)
        {
            System.IO.File.Delete(part);
            throw new CryptographicException("Die Prüfsumme stimmt nicht.");
        }
        System.IO.File.Move(part, File, overwrite: true);
    }

    private static async Task<string> HashAsync(string file, CancellationToken cancel)
    {
        await using var stream = System.IO.File.OpenRead(file);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, cancel));
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
