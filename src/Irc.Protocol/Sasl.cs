using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Irc.Protocol;

public interface ISaslMechanism
{
    string Name { get; }
    /// <summary>Antwort auf die Aufforderung des Servers. Wirft <see cref="SaslException"/>, wenn der Server sich falsch verhält.</summary>
    byte[] Respond(byte[] challenge);
    /// <summary>Hat der Server alles bewiesen, was das Verfahren verlangt?</summary>
    bool IsComplete { get; }
}

public sealed class SaslException(string message) : Exception(message);

public sealed class SaslPlain(string user, string password) : ISaslMechanism
{
    public string Name => "PLAIN";
    public bool IsComplete => true;
    public byte[] Respond(byte[] challenge) => Encoding.UTF8.GetBytes($"\0{user}\0{password}");
}

/// <summary>SCRAM-SHA-256 nach RFC 7677. Das Passwort verlässt den Rechner dabei nicht.</summary>
public sealed class SaslScramSha256(string user, string password, string? clientNonce = null) : ISaslMechanism
{
    private readonly string _nonce = clientNonce ?? Convert.ToBase64String(RandomNumberGenerator.GetBytes(18));
    private string _firstBare = "";
    private byte[] _serverSignature = [];
    private int _step;

    public string Name => "SCRAM-SHA-256";
    public bool IsComplete { get; private set; }

    public byte[] Respond(byte[] challenge) => _step++ switch
    {
        0 => First(),
        1 => Final(Encoding.UTF8.GetString(challenge)),
        2 => Verify(Encoding.UTF8.GetString(challenge)),
        _ => throw new SaslException("Unerwartete SCRAM-Nachricht"),
    };

    private byte[] First()
    {
        _firstBare = $"n={user.Replace("=", "=3D").Replace(",", "=2C")},r={_nonce}";
        return Encoding.UTF8.GetBytes("n,," + _firstBare);
    }

    private byte[] Final(string serverFirst)
    {
        var values = Parse(serverFirst);
        if (!values.TryGetValue('r', out var nonce) || !nonce.StartsWith(_nonce, StringComparison.Ordinal) || nonce.Length == _nonce.Length
            || !values.TryGetValue('s', out var saltText) || !values.TryGetValue('i', out var iterationText)
            || !int.TryParse(iterationText, NumberStyles.None, CultureInfo.InvariantCulture, out var iterations))
            throw new SaslException("Ungültige SCRAM-Antwort des Servers");
        if (iterations is < 4096 or > 1_000_000) throw new SaslException($"Unzulässige SCRAM-Rundenzahl {iterations}");

        var salted = Rfc2898DeriveBytes.Pbkdf2(password.Normalize(NormalizationForm.FormKC),
            Convert.FromBase64String(saltText), iterations, HashAlgorithmName.SHA256, 32);
        var clientKey = HMACSHA256.HashData(salted, "Client Key"u8);
        var withoutProof = $"c=biws,r={nonce}";
        var auth = Encoding.UTF8.GetBytes($"{_firstBare},{serverFirst},{withoutProof}");
        var proof = HMACSHA256.HashData(SHA256.HashData(clientKey), auth);
        for (var i = 0; i < proof.Length; i++) proof[i] ^= clientKey[i];
        _serverSignature = HMACSHA256.HashData(HMACSHA256.HashData(salted, "Server Key"u8), auth);
        return Encoding.UTF8.GetBytes($"{withoutProof},p={Convert.ToBase64String(proof)}");
    }

    private byte[] Verify(string serverFinal)
    {
        var values = Parse(serverFinal);
        if (values.TryGetValue('e', out var error)) throw new SaslException($"SCRAM abgelehnt: {error}");
        if (!values.TryGetValue('v', out var signature)
            || !CryptographicOperations.FixedTimeEquals(Convert.FromBase64String(signature), _serverSignature))
            throw new SaslException("Der Server konnte sich nicht ausweisen (SCRAM-Signatur falsch)");
        IsComplete = true;
        return [];
    }

    private static Dictionary<char, string> Parse(string text) => text.Split(',')
        .Where(p => p.Length >= 2 && p[1] == '=').GroupBy(p => p[0]).ToDictionary(g => g.Key, g => g.First()[2..]);
}
