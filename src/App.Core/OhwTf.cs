using System.Buffers.Text;
using System.Globalization;
using System.Net.Http.Headers;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace App.Core;

/// <summary>https://ohw.tf/docs: Jeder Upload braucht eine gelöste Rechenaufgabe, dafür kein Konto.</summary>
public sealed class OhwTf(string site = "https://ohw.tf") : IFileHost
{
    private const int MaxDifficulty = 26; // darüber rechnet ein Handy minutenlang

    private readonly HttpClient _http = new(new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(15), UseCookies = false, AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromMinutes(30),
        DefaultRequestHeaders = { { "User-Agent", "Beisl" } },
    };

    public string Name => "ohw.tf";
    public long MaxBytes => 50 * 1024 * 1024;

    public bool IsLink(string url) => url.StartsWith(site + "/f/", StringComparison.Ordinal);

    public async Task<UploadedFile> UploadAsync(string fileName, Stream content, string key, CancellationToken cancel)
    {
        using var challenge = await ReadAsync(await _http.GetAsync(site + "/api/challenge", cancel), cancel);
        var data = challenge.RootElement.GetProperty("data");
        var (salt, difficulty) = (data.GetProperty("salt").GetString()!, data.GetProperty("difficulty").GetInt32());
        if (difficulty > MaxDifficulty) throw new UploadException("ohw.tf nimmt gerade keine Dateien an");
        var nonce = await Task.Run(() => Solve(salt, difficulty, cancel), cancel);

        using var form = new MultipartFormDataContent
        {
            { new StringContent(salt), "salt" },
            { new StringContent(difficulty.ToString(CultureInfo.InvariantCulture)), "difficulty" },
            { new StringContent(data.GetProperty("expires").GetInt64().ToString(CultureInfo.InvariantCulture)), "expires" },
            { new StringContent(data.GetProperty("signature").GetString()!), "signature" },
            { new StringContent(nonce.ToString(CultureInfo.InvariantCulture)), "nonce" },
            { new StreamContent(content), "file", fileName },
        };
        using var result = await ReadAsync(await SendAsync(HttpMethod.Post, "", key, cancel, form), cancel);
        var file = ReadFile(result.RootElement.GetProperty("data"));
        // Der Link landet in einer Nachricht, darum nichts anderes als eine Webadresse annehmen.
        return Updater.IsSecure(file.Url) ? file : throw new UploadException("Die Antwort von ohw.tf ist unverständlich");
    }

    public async Task<IReadOnlyList<UploadedFile>> ListAsync(string key, CancellationToken cancel)
    {
        using var result = await ReadAsync(await SendAsync(HttpMethod.Get, "", key, cancel), cancel,
            denied: "ohw.tf nimmt diesen Schlüssel nicht. Er hat mindestens 16 Zeichen, nur Buchstaben, Ziffern, _ und -");
        // Die Adressen werden zu Links, darum gilt hier dasselbe wie beim Hochladen.
        return [.. result.RootElement.GetProperty("data").EnumerateArray().Select(ReadFile).Where(f => Updater.IsSecure(f.Url))];
    }

    public async Task DeleteAsync(UploadedFile file, string key, CancellationToken cancel) =>
        (await ReadAsync(await SendAsync(HttpMethod.Delete, "/" + Uri.EscapeDataString(file.Id), key, cancel), cancel, missingIsFine: true)).Dispose();

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string key, CancellationToken cancel, HttpContent? content = null)
    {
        using var request = new HttpRequestMessage(method, site + "/api/files" + path) { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        return await _http.SendAsync(request, cancel);
    }

    private UploadedFile ReadFile(JsonElement file)
    {
        var id = file.GetProperty("name").GetString()!;
        return new(Name, id, file.GetProperty("url").GetString() ?? "", file.GetProperty("originalName").GetString() ?? id,
            file.GetProperty("size").GetInt64(), file.GetProperty("createdOn").GetDateTime().ToUniversalTime(), file.GetProperty("viewCount").GetInt64());
    }

    private static async Task<JsonDocument> ReadAsync(HttpResponseMessage response, CancellationToken cancel, bool missingIsFine = false, string denied = "ohw.tf lässt das nicht zu")
    {
        using (response)
        {
            JsonDocument json;
            try
            {
                json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancel));
                var status = json.RootElement.GetProperty("statusCode").GetInt32();
                if (status == 0 || (status == 1 && missingIsFine)) return json;
                json.Dispose();
                throw new UploadException(status switch
                {
                    3 => denied,
                    6 => "Hat zu lange gedauert, versuch es noch einmal",
                    7 => "Für diese Stunde waren das genug Dateien, ohw.tf nimmt erst später wieder welche",
                    8 => "Die Datei ist zu groß für ohw.tf",
                    9 => "Solche Dateien nimmt ohw.tf nicht (Programme, Skripte, HTML, SVG)",
                    _ => $"ohw.tf meldet einen Fehler ({(int)response.StatusCode})",
                });
            }
            catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException)
            {
                throw new UploadException($"ohw.tf ist gerade gestört ({(int)response.StatusCode})", e);
            }
        }
    }

    /// <summary>Sucht die Zahl, mit der SHA-256("salt:zahl") mit genügend Nullbits beginnt.</summary>
    internal static long Solve(string salt, int difficulty, CancellationToken cancel)
    {
        var start = Encoding.UTF8.GetByteCount(salt) + 1;
        Span<byte> text = new byte[start + 20], hash = stackalloc byte[32];
        Encoding.UTF8.GetBytes(salt + ":", text);
        for (long nonce = 0; ; nonce++)
        {
            if ((nonce & 0xFFF) == 0) cancel.ThrowIfCancellationRequested();
            Utf8Formatter.TryFormat(nonce, text[start..], out var digits);
            SHA256.HashData(text[..(start + digits)], hash);
            if (BitOperations.LeadingZeroCount(System.Buffers.Binary.BinaryPrimitives.ReadUInt64BigEndian(hash)) >= difficulty) return nonce;
        }
    }
}
