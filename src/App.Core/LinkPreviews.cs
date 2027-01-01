using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

namespace App.Core;

/// <param name="Image">Bild als data:-Adresse, damit die Oberfläche selbst nichts lädt.</param>
public sealed record LinkPreview(string Url, string Site, string? Title, string? Description, string? Image);

/// <summary>Lädt Titel, Text und Bild einer verlinkten Seite. Adressen im eigenen Netz sind tabu.</summary>
public sealed partial class LinkPreviews : IDisposable
{
    private const int MaxPage = 512 * 1024, MaxImage = 3 * 1024 * 1024, MaxCached = 150;
    private static readonly string[] ImageTypes = ["image/png", "image/jpeg", "image/gif", "image/webp"];

    private readonly HttpClient _http;
    private readonly SemaphoreSlim _parallel = new(4);
    private readonly Dictionary<string, Task<LinkPreview?>> _cache = [];

    public LinkPreviews() : this(IsPublic) { }

    internal LinkPreviews(Func<IPAddress, bool> isAllowed)
    {
        _http = new(new SocketsHttpHandler
        {
            // Geprüft wird die Adresse, mit der wirklich verbunden wird, auch nach Weiterleitungen.
            ConnectCallback = async (context, cancel) =>
            {
                var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, cancel);
                if (addresses.Length == 0 || !addresses.All(isAllowed)) throw new HttpRequestException("Adresse nicht erlaubt");
                var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                try
                {
                    await socket.ConnectAsync(addresses, context.DnsEndPoint.Port, cancel);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            },
            UseCookies = false, MaxAutomaticRedirections = 4, AutomaticDecompression = DecompressionMethods.All,
        }) { Timeout = TimeSpan.FromSeconds(8) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (compatible; LinkPreview)");
        _http.DefaultRequestHeaders.Accept.ParseAdd("text/html,image/*;q=0.9");
    }

    public Task<LinkPreview?> GetAsync(string url)
    {
        lock (_cache)
        {
            if (_cache.TryGetValue(url, out var known)) return known;
            if (_cache.Count >= MaxCached) _cache.Remove(_cache.Keys.First());
            return _cache[url] = LoadAsync(url);
        }
    }

    /// <summary>Das Ziel gibt es nicht mehr.</summary>
    public void Forget(string url)
    {
        lock (_cache) _cache.Remove(url);
    }

    private async Task<LinkPreview?> LoadAsync(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) return null;
        await _parallel.WaitAsync();
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            using var response = await _http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (!response.IsSuccessStatusCode) return null;
            var final = response.RequestMessage!.RequestUri!;
            var type = response.Content.Headers.ContentType;
            if (ImageTypes.Contains(type?.MediaType)) return await ReadImageAsync(response, timeout.Token) is { } picture ? new(url, final.Host, null, null, picture) : null;
            if (type?.MediaType is not ("text/html" or "application/xhtml+xml")) return null;

            var bytes = await ReadAsync(response, MaxPage, cut: true, timeout.Token);
            var html = Decode(bytes!, type.CharSet);
            var meta = ReadMeta(html);
            string? Pick(params string[] names) => names.Select(n => meta.GetValueOrDefault(n)).FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
            var title = Pick("og:title", "twitter:title") ?? Clean(TitleTag().Match(html).Groups[1].Value);
            var description = Pick("og:description", "twitter:description", "description");
            string? image = null;
            if (Pick("og:image", "og:image:url", "twitter:image") is { } address && Uri.TryCreate(final, address, out var imageUri) && imageUri.Scheme is ("http" or "https"))
            {
                try
                {
                    using var picture = await _http.GetAsync(imageUri, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                    if (picture.IsSuccessStatusCode && ImageTypes.Contains(picture.Content.Headers.ContentType?.MediaType)) image = await ReadImageAsync(picture, timeout.Token);
                }
                catch (Exception e) when (IsExpected(e)) { } // dann eben ohne Bild
            }
            if (string.IsNullOrWhiteSpace(title) && image is null) return null;
            return new(url, Pick("og:site_name") ?? final.Host, Limit(title, 200), Limit(description, 300), image);
        }
        catch (Exception e) when (IsExpected(e)) { return null; }
        finally { _parallel.Release(); }
    }

    private static bool IsExpected(Exception e) => e is HttpRequestException or IOException or OperationCanceledException or SocketException or InvalidDataException or UriFormatException;

    private static async Task<string?> ReadImageAsync(HttpResponseMessage response, CancellationToken cancel) =>
        await ReadAsync(response, MaxImage, cut: false, cancel) is { Length: > 0 } bytes
            ? $"data:{response.Content.Headers.ContentType!.MediaType};base64,{Convert.ToBase64String(bytes)}" : null;

    private static async Task<byte[]?> ReadAsync(HttpResponseMessage response, int limit, bool cut, CancellationToken cancel)
    {
        if (!cut && response.Content.Headers.ContentLength > limit) return null;
        await using var stream = await response.Content.ReadAsStreamAsync(cancel);
        var result = new MemoryStream();
        var buffer = new byte[16 * 1024];
        int read;
        while ((read = await stream.ReadAsync(buffer, cancel)) > 0)
        {
            result.Write(buffer, 0, read);
            if (result.Length < limit) continue;
            if (!cut) return null;
            break;
        }
        return result.ToArray();
    }

    private static string Decode(byte[] bytes, string? charset)
    {
        charset ??= CharsetTag().Match(Encoding.ASCII.GetString(bytes, 0, Math.Min(bytes.Length, 2048))) is { Success: true } m ? m.Groups[1].Value : "utf-8";
        try { return Encoding.GetEncoding(charset.Trim('"', '\'')).GetString(bytes); }
        catch (ArgumentException) { return Encoding.UTF8.GetString(bytes); }
    }

    internal static Dictionary<string, string> ReadMeta(string html)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match tag in MetaTag().Matches(html))
        {
            string? name = null, content = null;
            foreach (Match attribute in Attribute().Matches(tag.Value))
            {
                var value = attribute.Groups["v"].Value;
                switch (attribute.Groups["n"].Value.ToLowerInvariant())
                {
                    case "property" or "name": name ??= value; break;
                    case "content": content = value; break;
                }
            }
            if (name is not null && content is not null) values.TryAdd(name, Clean(content));
        }
        return values;
    }

    private static string Clean(string text) => Spaces().Replace(WebUtility.HtmlDecode(text), " ").Trim();
    private static string? Limit(string? text, int length) => string.IsNullOrWhiteSpace(text) ? null : text.Length > length ? text[..length].TrimEnd() + "…" : text;

    /// <summary>Nur Adressen im öffentlichen Internet, sonst könnte ein Link Geräte im Heimnetz ansprechen.</summary>
    internal static bool IsPublic(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        var b = address.GetAddressBytes();
        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            return !(b[0] is 0 or 10 or 127 or >= 224 || (b[0] == 100 && b[1] is >= 64 and < 128) || (b[0] == 169 && b[1] == 254)
                || (b[0] == 172 && b[1] is >= 16 and < 32) || (b[0] == 192 && b[1] == 168) || (b[0] == 192 && b[1] == 0 && b[2] is (0 or 2))
                || (b[0] == 198 && b[1] is (18 or 19)));
        }
        // Weltweit vergeben ist nur 2000::/3; 6to4 und Teredo könnten private IPv4-Adressen verpacken.
        return (b[0] & 0xE0) == 0x20 && !(b[0] == 0x20 && b[1] == 0x02) && !(b[0] == 0x20 && b[1] == 0x01 && b[2] == 0 && b[3] == 0);
    }

    public void Dispose() => _http.Dispose();

    [GeneratedRegex(@"<meta\s[^>]{1,4000}>", RegexOptions.IgnoreCase)] private static partial Regex MetaTag();
    [GeneratedRegex("""(?<n>[a-zA-Z:-]+)\s*=\s*(?:"(?<v>[^"]*)"|'(?<v>[^']*)'|(?<v>[^\s"'>]+))""")] private static partial Regex Attribute();
    [GeneratedRegex(@"<title[^>]*>([^<]{1,1000})</title>", RegexOptions.IgnoreCase)] private static partial Regex TitleTag();
    [GeneratedRegex(@"<meta[^>]+charset\s*=\s*[""']?([\w-]+)", RegexOptions.IgnoreCase)] private static partial Regex CharsetTag();
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
}
