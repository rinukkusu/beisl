using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace App.Core.Tests;

public sealed class FileUploadTests : IDisposable
{
    private const string Salt = "61aa46e4491421bb2172d079c1d7b348";
    private readonly HttpListener _server = new();
    private readonly string _url;
    private readonly OhwTf _host;
    private readonly List<string> _requests = [];
    private string _body = "", _link = "https://ohw.tf/f/abc1234.png";
    private string? _answer;
    private int _difficulty = 10, _status = 200;
    private bool _hang;

    public FileUploadTests()
    {
        using (var probe = new TcpListener(IPAddress.Loopback, 0))
        {
            probe.Start();
            _url = $"http://localhost:{((IPEndPoint)probe.LocalEndpoint).Port}";
        }
        _server.Prefixes.Add(_url + "/");
        _server.Start();
        _host = new(_url);
        _ = ServeAsync();
    }

    private async Task ServeAsync()
    {
        while (_server.IsListening)
        {
            HttpListenerContext context;
            try { context = await _server.GetContextAsync(); }
            catch (Exception e) when (e is HttpListenerException or ObjectDisposedException) { return; }
            _requests.Add($"{context.Request.HttpMethod} {context.Request.Url!.PathAndQuery}");
            var challenge = context.Request.Url.AbsolutePath == "/api/challenge";
            if (!challenge)
            {
                using var reader = new StreamReader(context.Request.InputStream, Encoding.UTF8);
                _body = await reader.ReadToEndAsync();
                if (_hang) continue;
            }
            context.Response.StatusCode = challenge ? 200 : _status;
            await context.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes(challenge
                ? $$"""{"statusCode":0,"data":{"salt":"{{Salt}}","difficulty":{{_difficulty}},"expires":1798787737,"signature":"fffc"} }"""
                : _answer ?? $$"""{"statusCode":0,"data":{"name":"abc1234.png","url":"{{_link}}","deletionToken":"geheim"} }"""));
            context.Response.Close();
        }
    }

    private Task<UploadedFile> UploadAsync(byte[] content, string name = "bild.png", List<double>? progress = null, CancellationToken cancel = default) =>
        FileUploads.UploadAsync(_host, name, content.Length, _ => Task.FromResult<Stream>(new MemoryStream(content)), p => progress?.Add(p), cancel);

    private string Field(string name) => _body.Split($"name={name}\r\n\r\n").ElementAtOrDefault(1)?.Split("\r\n")[0] ?? "";

    [Fact]
    public async Task Upload_SolvesTheChallenge_AndReturnsTheLink()
    {
        var progress = new List<double>();
        var file = await UploadAsync(Encoding.UTF8.GetBytes(new string('x', 300_000)), "Übersicht.png", progress);

        Assert.Equal("https://ohw.tf/f/abc1234.png", file.Url);
        Assert.Equal(["GET /api/challenge", "POST /api/files"], _requests);
        Assert.Equal((Salt, "10", "1798787737", "fffc"), (Field("salt"), Field("difficulty"), Field("expires"), Field("signature")));
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{Salt}:{Field("nonce")}"));
        Assert.True(hash[0] == 0 && hash[1] < 64);
        Assert.Contains("filename*=utf-8''%C3%9Cbersicht.png", _body);
        Assert.Contains(new string('x', 300_000), _body);
        Assert.Equal(1, progress[^1]);
        Assert.Equal(progress.Order(), progress);
    }

    [Fact]
    public async Task Delete_UsesTheKeyFromTheUpload()
    {
        var file = await UploadAsync([1]);
        _answer = """{"statusCode":0,"data":null}""";
        await FileUploads.DeleteAsync(_host, file, default);
        Assert.Equal("DELETE /api/files/abc1234.png?token=geheim", _requests[^1]);

        // schon weg ist auch gelöscht
        (_status, _answer) = (404, """{"statusCode":1}""");
        await FileUploads.DeleteAsync(_host, file, default);
    }

    [Theory]
    [InlineData(429, """{"statusCode":7}""", "Für diese Stunde")]
    [InlineData(415, """{"statusCode":9}""", "Solche Dateien")]
    [InlineData(500, """{"statusCode":42}""", "Fehler (500)")]
    [InlineData(502, "<html>Bad Gateway</html>", "gestört (502)")]
    [InlineData(200, """{"statusCode":0,"data":{"name":"a","url":"javascript:alert(1)","deletionToken":"b"}}""", "unverständlich")]
    public async Task Refusals_BecomeReadableMessages(int status, string answer, string expected)
    {
        (_status, _answer) = (status, answer);
        Assert.Contains(expected, (await Assert.ThrowsAsync<UploadException>(() => UploadAsync([1]))).Message);
    }

    [Fact]
    public async Task HopelessFiles_AreNotEvenSent()
    {
        Assert.Contains("leer", (await Assert.ThrowsAsync<UploadException>(() => UploadAsync([]))).Message);
        var tooBig = () => FileUploads.UploadAsync(_host, "film.mp4", _host.MaxBytes + 1, _ => throw new InvalidOperationException(), _ => { }, default);
        Assert.Contains("50 MB", (await Assert.ThrowsAsync<UploadException>(tooBig)).Message);
        Assert.Empty(_requests);
    }

    [Fact]
    public async Task UnreachableHost_IsExplained()
    {
        _server.Stop();
        Assert.Contains("Verbindung zu ohw.tf", (await Assert.ThrowsAsync<UploadException>(() => UploadAsync([1]))).Message);
    }

    [Fact]
    public async Task AbsurdChallenge_IsRefused()
    {
        _difficulty = 60;
        await Assert.ThrowsAsync<UploadException>(() => UploadAsync([1]));
        Assert.Single(_requests);
    }

    [Fact]
    public async Task Cancel_StopsTheUpload()
    {
        _hang = true;
        using var stop = new CancellationTokenSource(300);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => UploadAsync([1], cancel: stop.Token));
    }

    [Fact]
    public void Find_KnowsOhwTf_AndOff()
    {
        var uploads = new FileUploads();
        Assert.Equal("ohw.tf", uploads.Find(new AppSettings().FileHost)?.Name);
        Assert.Null(uploads.Find(""));
        Assert.Null(uploads.Find("gibt.es.nicht"));
    }

    [Theory]
    [InlineData(500, "500 Bytes")]
    [InlineData(20_480, "20 KB")]
    [InlineData(1_572_864, "1,5 MB")]
    public void FormatSize_IsShort(long bytes, string expected)
    {
        var before = Thread.CurrentThread.CurrentCulture;
        try
        {
            Thread.CurrentThread.CurrentCulture = new("de-AT");
            Assert.Equal(expected, FileUploads.FormatSize(bytes));
        }
        finally { Thread.CurrentThread.CurrentCulture = before; }
    }

    public void Dispose() => _server.Close();
}
