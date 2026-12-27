namespace Irc.Client;

public sealed record IrcOptions
{
    public required string Host { get; init; }
    public int Port { get; init; } = 6697;
    public bool Tls { get; init; } = true;
    /// <summary>SHA-256 eines Zertifikats, dem ausdrücklich vertraut wird (z. B. selbst signiert).</summary>
    public string? TrustedFingerprint { get; init; }
    public required string Nick { get; init; }
    public string? UserName { get; init; }
    public string? RealName { get; init; }
    public string? ServerPassword { get; init; }
    public string? SaslUser { get; init; }
    public string? SaslPassword { get; init; }
    /// <summary>Netzwerk-ID bei einem Bouncer wie soju.</summary>
    public string? BouncerNetworkId { get; init; }

    /// <summary>Dauerhaftes Sendetempo; kurze Stöße gehen sofort raus.</summary>
    public double LinesPerSecond { get; init; } = 1.5;
    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(20);
    public TimeSpan PingAfter { get; init; } = TimeSpan.FromSeconds(90);
    public TimeSpan PingTimeout { get; init; } = TimeSpan.FromSeconds(45);
    /// <summary>Kürzere Geduld, wenn ausdrücklich geprüft wird.</summary>
    public TimeSpan CheckTimeout { get; init; } = TimeSpan.FromSeconds(8);
    public TimeSpan FirstRetryDelay { get; init; } = TimeSpan.FromSeconds(2);
    public TimeSpan MaxRetryDelay { get; init; } = TimeSpan.FromMinutes(5);
}

/// <summary>Fehler, bei dem ein neuer Versuch ohne Zutun des Nutzers nichts bringt.</summary>
public class FatalIrcException(string message) : Exception(message);

public sealed class UntrustedCertificateException(string fingerprint, string reason)
    : FatalIrcException($"Dem Zertifikat des Servers wird nicht vertraut ({reason})")
{
    public string Fingerprint { get; } = fingerprint;
}
