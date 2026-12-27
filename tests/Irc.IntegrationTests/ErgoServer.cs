using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace Irc.IntegrationTests;

/// <summary>Startet für die Testläufe einen eigenen Ergo-Server in Docker und räumt ihn wieder weg.</summary>
public sealed class ErgoServer : IAsyncLifetime
{
    public const string Image = "ghcr.io/ergochat/ergo:stable";

    private string _container = "";
    public int TlsPort { get; private set; }
    public int PlainPort { get; private set; }

    public async Task InitializeAsync()
    {
        _container = await DockerAsync("run", "-d", "--rm", "--label", "irc-client-test", "-p", "127.0.0.1::6697", "-p", "127.0.0.1::6667",
            "-e", "ERGO__FAKELAG__ENABLED=false", "-e", """ERGO__SERVER__IP_LIMITS={"count":false,"throttle":false}""", Image);
        TlsPort = await PortAsync(_container, 6697);
        PlainPort = await PortAsync(_container, 6667);
        await WaitForGreetingAsync(PlainPort);
    }

    public async Task DisposeAsync()
    {
        if (_container.Length > 0) await DockerAsync("rm", "-f", _container);
    }

    internal static async Task<int> PortAsync(string container, int port)
    {
        var mapping = await DockerAsync("port", container, $"{port}/tcp");
        return int.Parse(mapping.Split('\n')[0].Trim().Split(':')[^1]);
    }

    /// <summary>Docker nimmt Verbindungen schon an, bevor der Server darin bereit ist. Darum auf eine Antwort warten.</summary>
    internal static async Task WaitForGreetingAsync(int port)
    {
        for (var i = 0; i < 100; i++)
        {
            try
            {
                using var tcp = new TcpClient();
                await tcp.ConnectAsync(IPAddress.Loopback, port);
                await tcp.GetStream().WriteAsync("CAP LS 302\r\n"u8.ToArray());
                if (await tcp.GetStream().ReadAsync(new byte[1]).AsTask().WaitAsync(TimeSpan.FromSeconds(1)) > 0) return;
            }
            catch (Exception e) when (e is SocketException or IOException or TimeoutException) { }
            await Task.Delay(100);
        }
        throw new TimeoutException("Der Testserver ist nicht gestartet");
    }

    internal static async Task<string> DockerAsync(params string[] arguments) => await DockerAsync(arguments, "");

    internal static async Task<string> DockerAsync(string[] arguments, string input)
    {
        using var process = Process.Start(new ProcessStartInfo("docker", arguments)
        {
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
        }) ?? throw new InvalidOperationException("Docker fehlt");
        await process.StandardInput.WriteAsync(input);
        process.StandardInput.Close();
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        if (process.ExitCode != 0) throw new InvalidOperationException($"docker {arguments[0]}: {await error}");
        return (await output).Trim();
    }
}

[CollectionDefinition("Ergo")]
public sealed class ErgoCollection : ICollectionFixture<ErgoServer>;
