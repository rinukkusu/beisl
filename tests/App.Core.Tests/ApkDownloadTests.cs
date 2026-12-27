using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace App.Core.Tests;

public sealed class ApkDownloadTests : IDisposable
{
    private readonly HttpListener _server = new();
    private readonly string _url, _folder = Path.Combine(Path.GetTempPath(), "irc-client-apk-" + Guid.NewGuid().ToString("N"));
    private readonly byte[] _apk = RandomNumberGenerator.GetBytes(5000);
    private string _tag = "v1.10.0", _asset = "Beisl-android.apk";
    private string? _link;
    private bool _tampered;
    private int _downloads;

    public ApkDownloadTests()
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
            var isApk = context.Request.Url!.AbsolutePath == "/apk";
            if (isApk) _downloads++;
            else Assert.Equal("/releases/latest", context.Request.Url.AbsolutePath);
            var body = isApk ? _tampered ? new byte[_apk.Length] : _apk : Encoding.UTF8.GetBytes($$"""
                {"tag_name":"{{_tag}}","assets":[
                    {"name":"BeislApp-win-Setup.exe","digest":"sha256:00","browser_download_url":"{{_url}}exe"},
                    {"name":"{{_asset}}","digest":"sha256:{{Convert.ToHexStringLower(SHA256.HashData(_apk))}}","browser_download_url":"{{_link ?? _url + "apk"}}"}]}
                """);
            await context.Response.OutputStream.WriteAsync(body);
            context.Response.Close();
        }
    }

    private sealed class Packages(ApkDownload download) : IUpdatePackages
    {
        public bool NeedsExit => false;
        public bool IsMetered { get; set; }
        public int Applied { get; private set; }
        public Task<string?> FindAsync(CancellationToken cancel) => download.FindAsync(cancel);
        public Task DownloadAsync(CancellationToken cancel) => download.DownloadAsync(cancel);
        public Task ApplyAsync() { Applied++; return Task.CompletedTask; }
    }

    private ApkDownload Create(string current = "1.9.0") => new(_url, _folder, current);

    [Fact]
    public async Task NewVersion_IsDownloadedOnce()
    {
        var download = Create();
        var packages = new Packages(download);
        using (var updater = new Updater(packages))
        {
            await updater.CheckAsync(askIfMetered: true);
            Assert.Equal((UpdateStep.Ready, "1.10.0"), (updater.Step, updater.NewVersion));
            Assert.Equal(_apk, File.ReadAllBytes(download.File));
            await updater.ApplyAsync(() => Assert.Fail("Android beendet die App selbst."));
            Assert.Equal(1, packages.Applied);
        }
        // Nach einem Neustart der App liegt die Datei noch da.
        using var later = new Updater(new Packages(Create()));
        await later.CheckAsync();
        Assert.Equal((UpdateStep.Ready, 1), (later.Step, _downloads));
    }

    [Fact]
    public async Task MeteredNetwork_AsksFirst()
    {
        using var updater = new Updater(new Packages(Create()) { IsMetered = true });
        await updater.CheckAsync(askIfMetered: true);
        Assert.Equal((UpdateStep.Available, 0), (updater.Step, _downloads));
        await updater.CheckAsync();
        Assert.Equal((UpdateStep.Ready, 1), (updater.Step, _downloads));
    }

    [Fact]
    public async Task TamperedFile_IsRejected()
    {
        _tampered = true;
        using var updater = new Updater(new Packages(Create()));
        await updater.CheckAsync();
        Assert.Equal(UpdateStep.Failed, updater.Step);
        Assert.Empty(Directory.GetFiles(_folder));
    }

    [Theory]
    [InlineData("1.10.0")]
    [InlineData("1.11.0")]
    [InlineData("2.0.0")]
    public async Task InstalledVersion_IsUpToDateAndCleansUp(string current)
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(Path.Combine(_folder, "update.apk"), "alt");
        Assert.Null(await Create(current).FindAsync(default));
        Assert.False(Directory.Exists(_folder));
    }

    [Fact]
    public async Task OnlyUsableReleases_Count()
    {
        _asset = "etwas-anderes.apk";
        Assert.Null(await Create().FindAsync(default));
        (_asset, _link) = ("Beisl-android.apk", "http://example.org/beisl.apk");
        Assert.Null(await Create().FindAsync(default));
        (_link, _tag) = (null, "nightly");
        Assert.Null(await Create().FindAsync(default));
    }

    public void Dispose()
    {
        _server.Close();
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }
}
