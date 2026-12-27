using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Velopack.Locators;

namespace App.Core.Tests;

public sealed class UpdaterTests : IDisposable
{
    private readonly HttpListener _server = new();
    private readonly string _url, _folder = Directory.CreateTempSubdirectory("irc-client-updater-").FullName;
    private readonly byte[] _package = RandomNumberGenerator.GetBytes(5000);
    private string _version = "1.1.0";
    private bool _tampered;

    public UpdaterTests()
    {
        using (var probe = new TcpListener(IPAddress.Loopback, 0))
        {
            probe.Start();
            _url = $"http://localhost:{((IPEndPoint)probe.LocalEndpoint).Port}/";
        }
        _server.Prefixes.Add(_url);
        _server.Start();
        _ = ServeAsync();
    }

    private async Task ServeAsync()
    {
        while (_server.IsListening)
        {
            HttpListenerContext context;
            try { context = await _server.GetContextAsync(); }
            catch (Exception e) when (e is HttpListenerException or ObjectDisposedException) { return; }
            var name = $"BeislApp-{_version}-full.nupkg";
            var body = context.Request.Url!.AbsolutePath.EndsWith(".nupkg", StringComparison.Ordinal)
                ? _tampered ? new byte[_package.Length] : _package
                : Encoding.UTF8.GetBytes($$"""{"Assets":[{"PackageId":"BeislApp","Version":"{{_version}}","Type":"Full","FileName":"{{name}}","SHA1":"{{Convert.ToHexString(SHA1.HashData(_package))}}","SHA256":"{{Convert.ToHexString(SHA256.HashData(_package))}}","Size":{{_package.Length}}}]}""");
            await context.Response.OutputStream.WriteAsync(body);
            context.Response.Close();
        }
    }

    private Updater Create(string? url = null) => new(url ?? _url, new TestVelopackLocator("BeislApp", "1.0.0", _folder, null, null, null, "win"));

    [Fact]
    public async Task NewVersion_IsDownloadedAndWaitsForRestart()
    {
        using var updater = Create();
        var steps = new List<UpdateStep>();
        updater.Changed += () => steps.Add(updater.Step);
        await updater.CheckAsync();
        Assert.Equal([UpdateStep.Checking, UpdateStep.Downloading, UpdateStep.Ready], steps);
        Assert.Equal("1.1.0", updater.NewVersion);
        Assert.Equal(_package, File.ReadAllBytes(Assert.Single(Directory.GetFiles(_folder, "*.nupkg"))));
    }

    [Fact]
    public async Task SameVersion_IsUpToDate()
    {
        _version = "1.0.0";
        using var updater = Create();
        await updater.CheckAsync();
        Assert.Equal(UpdateStep.UpToDate, updater.Step);
    }

    [Fact]
    public async Task TamperedPackage_IsRejected()
    {
        _tampered = true;
        using var updater = Create();
        await updater.CheckAsync();
        Assert.Equal(UpdateStep.Failed, updater.Step);
        Assert.Empty(Directory.GetFiles(_folder, "*.nupkg"));
    }

    [Fact]
    public async Task UnreachableServer_CanBeRetried()
    {
        _server.Stop();
        using var updater = Create();
        await updater.CheckAsync();
        Assert.Equal(UpdateStep.Failed, updater.Step);
        _server.Start();
        _ = ServeAsync();
        await updater.CheckAsync();
        Assert.Equal(UpdateStep.Ready, updater.Step);
    }

    [Theory]
    [InlineData("https://example.org/irc", true)]
    [InlineData("https://github.com/name/repo", true)]
    [InlineData("http://localhost:8000/", true)]
    [InlineData("http://example.org/irc", false)]
    [InlineData("file:///C:/tmp", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void OnlySecureSources(string? url, bool available)
    {
        Assert.Equal(available, Updater.IsSecure(url));
        using var updater = Create(url ?? "");
        Assert.Equal(available, updater.IsAvailable);
    }

    public void Dispose()
    {
        _server.Close();
        Directory.Delete(_folder, recursive: true);
    }
}
