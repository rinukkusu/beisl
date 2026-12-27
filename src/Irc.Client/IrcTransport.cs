using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Irc.Client;

/// <summary>Zeilenweise Verbindung über TCP oder TLS.</summary>
internal sealed class IrcTransport : IAsyncDisposable
{
    private const int MaxLine = 64 * 1024;
    private static readonly UTF8Encoding StrictUtf8 = new(false, throwOnInvalidBytes: true);

    private readonly TcpClient _tcp;
    private readonly Stream _stream;
    private readonly SemaphoreSlim _writing = new(1, 1);
    private readonly byte[] _buffer = new byte[16 * 1024];
    private readonly MemoryStream _line = new();
    private int _position, _length;

    private IrcTransport(TcpClient tcp, Stream stream) => (_tcp, _stream) = (tcp, stream);

    public static async Task<IrcTransport> ConnectAsync(IrcOptions options, CancellationToken cancel)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(options.ConnectTimeout);
        var tcp = new TcpClient { NoDelay = true };
        try
        {
            await tcp.ConnectAsync(options.Host, options.Port, timeout.Token);
            if (!options.Tls) return new(tcp, tcp.GetStream());

            UntrustedCertificateException? untrusted = null;
            var tls = new SslStream(tcp.GetStream());
            try
            {
                await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
                {
                    TargetHost = options.Host,
                    RemoteCertificateValidationCallback = (_, certificate, _, errors) =>
                    {
                        if (errors == SslPolicyErrors.None) return true;
                        var fingerprint = certificate is null ? "" : Fingerprint(certificate);
                        if (fingerprint.Length > 0 && fingerprint.Equals(options.TrustedFingerprint, StringComparison.OrdinalIgnoreCase)) return true;
                        untrusted = new(fingerprint, Describe(errors));
                        return false;
                    },
                }, timeout.Token);
            }
            catch when (untrusted is not null)
            {
                throw untrusted;
            }
            return new(tcp, tls);
        }
        catch (Exception e)
        {
            tcp.Dispose();
            if (e is OperationCanceledException && !cancel.IsCancellationRequested)
                throw new TimeoutException("Der Server antwortet nicht");
            throw;
        }
    }

    /// <summary>Nächste Zeile oder null am Ende der Verbindung.</summary>
    public async ValueTask<string?> ReadLineAsync(CancellationToken cancel)
    {
        while (true)
        {
            var newline = _buffer.AsSpan(_position, _length - _position).IndexOf((byte)'\n');
            var take = newline < 0 ? _length - _position : newline;
            if (_line.Length <= MaxLine) _line.Write(_buffer, _position, take);
            _position += take;
            if (newline >= 0)
            {
                _position++;
                var tooLong = _line.Length > MaxLine;
                var text = tooLong ? "" : Decode(_line.GetBuffer().AsSpan(0, (int)_line.Length).TrimEnd((byte)'\r'));
                _line.SetLength(0);
                if (text.Length == 0) continue;
                return text;
            }
            _position = 0;
            _length = await _stream.ReadAsync(_buffer, cancel);
            if (_length == 0) return null;
        }
    }

    public async Task WriteLineAsync(string line, CancellationToken cancel)
    {
        var bytes = Encoding.UTF8.GetBytes(line + "\r\n");
        await _writing.WaitAsync(cancel);
        try
        {
            await _stream.WriteAsync(bytes, cancel);
            await _stream.FlushAsync(cancel);
        }
        finally
        {
            _writing.Release();
        }
    }

    // Alte Clients senden noch Latin-1.
    private static string Decode(ReadOnlySpan<byte> bytes)
    {
        try { return StrictUtf8.GetString(bytes); }
        catch (DecoderFallbackException) { return Encoding.Latin1.GetString(bytes); }
    }

    private static string Fingerprint(X509Certificate certificate) => certificate.GetCertHashString(HashAlgorithmName.SHA256);

    private static string Describe(SslPolicyErrors errors) =>
        errors.HasFlag(SslPolicyErrors.RemoteCertificateNameMismatch) ? "falscher Servername"
        : errors.HasFlag(SslPolicyErrors.RemoteCertificateNotAvailable) ? "kein Zertifikat"
        : "selbst signiert, abgelaufen oder unbekannter Aussteller";

    public async ValueTask DisposeAsync()
    {
        _tcp.Dispose();
        await _stream.DisposeAsync();
    }
}
