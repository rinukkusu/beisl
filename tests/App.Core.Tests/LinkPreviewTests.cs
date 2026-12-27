using System.Net;
using System.Net.Sockets;
using System.Text;

namespace App.Core.Tests;

public sealed class LinkPreviewTests : IDisposable
{
    private readonly HttpListener _server = new();
    private readonly string _base;
    private readonly Dictionary<string, (string Type, byte[] Body, string? Location)> _pages = [];
    private int _requests;

    public LinkPreviewTests()
    {
        using (var probe = new TcpListener(IPAddress.Loopback, 0))
        {
            probe.Start();
            _base = $"http://localhost:{((IPEndPoint)probe.LocalEndpoint).Port}/";
        }
        _server.Prefixes.Add(_base);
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
            Interlocked.Increment(ref _requests);
            var (type, body, location) = _pages.GetValueOrDefault(context.Request.Url!.AbsolutePath, ("text/html", [], null));
            if (location is not null) (context.Response.StatusCode, context.Response.RedirectLocation) = (302, location);
            context.Response.ContentType = type;
            try { await context.Response.OutputStream.WriteAsync(body); context.Response.Close(); }
            catch (HttpListenerException) { } // Client hat genug gelesen
        }
    }

    private void Page(string path, string html, string type = "text/html; charset=utf-8") => _pages[path] = (type, Encoding.UTF8.GetBytes(html), null);

    [Fact]
    public async Task Page_WithMetadataAndImage()
    {
        Page("/a", """
            <html><head><title>Falscher Titel</title><meta content="Käse &amp; Brot" property='og:title'>
            <meta name="description" content="Zeile
              zwei"><meta property="og:image" content="/bild.png"></head>
            """);
        _pages["/bild.png"] = ("image/png", [1, 2, 3], null);
        using var previews = new LinkPreviews(_ => true);
        var preview = await previews.GetAsync(_base + "a");
        Assert.Equal(new LinkPreview(_base + "a", "localhost", "Käse & Brot", "Zeile zwei", "data:image/png;base64,AQID"), preview);
        await previews.GetAsync(_base + "a");
        Assert.Equal(2, _requests); // Seite und Bild, danach aus dem Speicher
    }

    [Fact]
    public async Task Unsuitable_GivesNothing()
    {
        Page("/leer", "<html></html>");
        Page("/svg", "<svg/>", "image/svg+xml");
        _pages["/riesig"] = ("image/png", new byte[4 * 1024 * 1024], null);
        using var previews = new LinkPreviews(_ => true);
        foreach (var url in new[] { _base + "leer", _base + "svg", _base + "riesig", "ftp://localhost/x", "http://localhost:1/zu" })
            Assert.Null(await previews.GetAsync(url));
    }

    [Fact]
    public async Task HugePage_IsCutOff()
    {
        Page("/lang", "<title>Kopf reicht</title>" + new string('x', 5_000_000));
        using var previews = new LinkPreviews(_ => true);
        Assert.Equal("Kopf reicht", (await previews.GetAsync(_base + "lang"))?.Title);
    }

    [Fact]
    public async Task LocalNetwork_IsNeverContacted()
    {
        Page("/geheim", "<title>Router</title>");
        using var previews = new LinkPreviews();
        Assert.Null(await previews.GetAsync(_base + "geheim"));
        Assert.Equal(0, _requests);
    }

    [Theory]
    [InlineData("8.8.8.8", true)]
    [InlineData("192.0.66.1", true)]
    [InlineData("198.51.0.1", true)]
    [InlineData("2606:4700::1111", true)]
    [InlineData("127.0.0.1", false)]
    [InlineData("10.1.2.3", false)]
    [InlineData("172.20.0.1", false)]
    [InlineData("192.168.1.20", false)]
    [InlineData("169.254.169.254", false)]
    [InlineData("100.100.1.1", false)]
    [InlineData("0.0.0.0", false)]
    [InlineData("::1", false)]
    [InlineData("fe80::1", false)]
    [InlineData("fd00::1", false)]
    [InlineData("::ffff:192.168.0.1", false)]
    [InlineData("64:ff9b::c0a8:1", false)]
    [InlineData("2002:c0a8:1::", false)]
    public void PublicAddresses(string address, bool expected) => Assert.Equal(expected, LinkPreviews.IsPublic(IPAddress.Parse(address)));

    [Theory]
    [InlineData("von:anna treffen", "treffen", "anna")]
    [InlineData("treffen morgen", "treffen morgen", null)]
    [InlineData("von: x", "x", null)]
    public void SearchQuery_Filter(string text, string words, string? nick) => Assert.Equal(new SearchQuery(words, nick), SearchQuery.Parse(text));

    public void Dispose() => _server.Close();
}
