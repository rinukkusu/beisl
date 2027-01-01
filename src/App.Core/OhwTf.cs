using System.Buffers.Text;
using System.Globalization;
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

    public async Task<UploadedFile> UploadAsync(string fileName, Stream content, CancellationToken cancel)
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
        using var result = await ReadAsync(await _http.PostAsync(site + "/api/files", form, cancel), cancel);
        var file = result.RootElement.GetProperty("data");
        // Der Link landet in einer Nachricht, darum nichts anderes als eine Webadresse annehmen.
        if (file.GetProperty("url").GetString() is not { } url || !Updater.IsSecure(url)) throw new UploadException("Die Antwort von ohw.tf ist unverständlich");
        return new(url, $"{Uri.EscapeDataString(file.GetProperty("name").GetString()!)}?token={Uri.EscapeDataString(file.GetProperty("deletionToken").GetString()!)}");
    }

    public async Task DeleteAsync(UploadedFile file, CancellationToken cancel) =>
        (await ReadAsync(await _http.DeleteAsync($"{site}/api/files/{file.DeleteKey}", cancel), cancel, missingIsFine: true)).Dispose();

    private static async Task<JsonDocument> ReadAsync(HttpResponseMessage response, CancellationToken cancel, bool missingIsFine = false)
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
                    3 => "ohw.tf lässt das nicht zu",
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
