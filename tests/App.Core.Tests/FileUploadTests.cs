using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Irc.Storage;

namespace App.Core.Tests;

public sealed class FileUploadTests : IDisposable
{
    private const string Salt = "61aa46e4491421bb2172d079c1d7b348";
    private readonly HttpListener _server = new();
    private readonly string _url;
    private readonly OhwTf _host;
    private readonly ChatDatabase _database = new(":memory:");
    private readonly ChatService _chat;
    private readonly FileUploads _uploads;
    private readonly List<string> _requests = [], _keys = [];
    private string _body = "", _link = "https://ohw.tf/f/abc1234.png";
    private string? _answer;
    private int _difficulty = 10, _status = 200;
    private bool _hang;
    private Func<string> _list = () => """{"statusCode":0,"data":[]}""";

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
        _chat = new(_database, new NoSecrets());
        _uploads = new(_chat, [_host]);
        _ = ServeAsync();
    }

    private sealed class NoSecrets : ISecretStore
    {
        public string? Get(string key) => null;
        public void Set(string key, string? secret) { }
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
                _keys.Add(context.Request.Headers["Authorization"] ?? "");
                using var reader = new StreamReader(context.Request.InputStream, Encoding.UTF8);
                _body = await reader.ReadToEndAsync();
                if (_hang) continue;
            }
            context.Response.StatusCode = challenge ? 200 : _status;
            await context.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes(challenge
                ? $$"""{"statusCode":0,"data":{"salt":"{{Salt}}","difficulty":{{_difficulty}},"expires":1798787737,"signature":"fffc"} }"""
                : context.Request.HttpMethod == "GET" ? _list() : _answer ?? $$"""{"statusCode":0,"data":{{File("abc1234.png", "bild.png", _link)}} }"""));
            context.Response.Close();
        }
    }

    private Task<UploadedFile> UploadAsync(byte[] content, string name = "bild.png", List<double>? progress = null, CancellationToken cancel = default) =>
        _uploads.UploadAsync(_host, name, content.Length, _ => Task.FromResult<Stream>(new MemoryStream(content)), p => progress?.Add(p), cancel);

    private static string File(string name, string original, string? link = null, int minute = 0) =>
        $$"""{"name":"{{name}}","url":"{{link ?? "https://ohw.tf/f/" + name}}","originalName":"{{original}}","size":5,"viewCount":3,"createdOn":"2027-01-01T10:{{minute:00}}:00Z","deletionToken":"geheim"}""";

    private static string List(params string[] files) => $$"""{"statusCode":0,"data":[{{string.Join(",", files)}}]}""";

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
    public async Task Delete_UsesTheKeyOfTheUpload()
    {
        var file = await UploadAsync([1]);
        _answer = """{"statusCode":0,"data":null}""";
        Assert.Equal(file, _uploads.FindFile(file.Url));
        var deleted = new List<string>();
        _uploads.Deleted += deleted.Add;
        await _uploads.DeleteAsync(file);
        Assert.Equal("DELETE /api/files/abc1234.png", _requests[^1]);
        Assert.Matches("^Bearer [a-z]+-[a-z]+-[a-z]+-[0-9]{4}$", _keys[0]);
        Assert.Equal(_keys[0], _keys[1]);
        Assert.Equal([file.Url], deleted);
        Assert.Empty(_uploads.Files);

        // schon weg ist auch gelöscht
        (_status, _answer) = (404, """{"statusCode":1}""");
        await _uploads.DeleteAsync(file);
    }

    [Fact]
    public async Task RefusedDelete_KeepsTheFile()
    {
        var file = await UploadAsync([1]);
        (_status, _answer) = (403, """{"statusCode":3}""");
        await Assert.ThrowsAsync<UploadException>(() => _uploads.DeleteAsync(file));
        Assert.Equal([file], _uploads.Files);
    }

    [Fact]
    public async Task Load_ShowsTheListOfTheKey_NewestFirst()
    {
        await _uploads.LoadAsync();
        Assert.Empty(_requests); // ohne Schlüssel gibt es nichts zu fragen

        await UploadAsync([1]);
        _list = () => List(File("a.png", "alt.png", minute: 1), File("b.png", "neu.png", minute: 2), File("c.png", "böse", "javascript:alert(1)"));
        await new FileUploads(_chat, [_host]).LoadAsync(); // der Schlüssel überlebt einen Neustart
        await _uploads.LoadAsync();
        Assert.Equal(["neu.png", "alt.png"], _uploads.Files.Select(f => f.Name));
        Assert.Equal((5, 3, new DateTime(2027, 1, 1, 10, 2, 0, DateTimeKind.Utc)), (_uploads.Files[0].Size, _uploads.Files[0].Views, _uploads.Files[0].Time));
        Assert.Single(_keys.Distinct());
    }

    [Fact]
    public async Task Load_KeepsWhatWasUploadedMeanwhile()
    {
        var file = new UploadedFile("ohw.tf", "x.png", "https://ohw.tf/f/x.png", "x.png", 1, DateTime.UtcNow, 0);
        var uploads = new FileUploads(_chat, [new SlowHost(file)]);
        _chat.UpdateSettings(_chat.Settings with { FileKeys = new Dictionary<string, string> { ["ohw.tf"] = "k" } });
        var loading = uploads.LoadAsync();
        await uploads.UploadAsync(uploads.Hosts[0], "x.png", 1, _ => Task.FromResult<Stream>(new MemoryStream([1])), _ => { }, default);
        await loading;
        Assert.Equal([file], uploads.Files);
    }

    /// <summary>Die Liste braucht länger als das Hochladen und weiß davon nichts.</summary>
    private sealed class SlowHost(UploadedFile file) : IFileHost
    {
        public string Name => "ohw.tf";
        public long MaxBytes => 100;
        public bool IsLink(string url) => false;
        public Task<UploadedFile> UploadAsync(string fileName, Stream content, string key, CancellationToken cancel) => Task.FromResult(file);
        public async Task<IReadOnlyList<UploadedFile>> ListAsync(string key, CancellationToken cancel) { await Task.Delay(200, cancel); return []; }
        public Task DeleteAsync(UploadedFile file, string key, CancellationToken cancel) => Task.CompletedTask;
    }

    [Fact]
    public async Task UseKey_SwitchesToTheListOfAnotherDevice()
    {
        await UploadAsync([1]);
        var own = _uploads.GetKey(_host);
        _list = () => """{"statusCode":3}""";
        Assert.Contains("16 Zeichen", (await Assert.ThrowsAsync<UploadException>(() => _uploads.UseKeyAsync(_host, "zu-kurz"))).Message);
        await Assert.ThrowsAsync<UploadException>(() => _uploads.UseKeyAsync(_host, "Schlüssel-mit-Umlaut"));
        Assert.Equal((own, 1), (_uploads.GetKey(_host), _uploads.Files.Count));

        _list = () => List(File("b.png", "vom Handy.png"));
        await _uploads.UseKeyAsync(_host, "  schluessel-vom-handy ");
        Assert.Equal("Bearer schluessel-vom-handy", _keys[^1]);
        Assert.Equal(["vom Handy.png"], _uploads.Files.Select(f => f.Name));
        Assert.Equal("schluessel-vom-handy", _database.GetSetting<AppSettings>("app")!.FileKeys["ohw.tf"]);

        await _uploads.UseKeyAsync(_host, " "); // leer: ein neuer
        Assert.Matches("^[a-z]+-[a-z]+-[a-z]+-[0-9]{4}$", _uploads.GetKey(_host));
    }

    [Fact]
    public async Task LookUp_AsksOnceForAllLinks_AndOnlyForOurHost()
    {
        string Own(string name) => $"{_url}/f/{name}";
        _uploads.LookUp(Own("a.png"));
        await Task.Delay(500);
        Assert.Empty(_requests); // nie etwas hochgeladen

        await UploadAsync([1]);
        _requests.Clear();
        _list = () => List(File("a.png", "a.png", Own("a.png")));
        var found = new TaskCompletionSource();
        _uploads.Changed += () => found.TrySetResult();
        foreach (var url in new[] { Own("a.png"), Own("fremd.png"), Own("a.png"), "https://example.com/f/a.png" }) _uploads.LookUp(url);
        await found.Task.WaitAsync(TimeSpan.FromSeconds(5));
        _uploads.LookUp(Own("fremd.png")); // schon gefragt
        await Task.Delay(700);
        Assert.Equal(["GET /api/files"], _requests);
    }

    [Theory]
    [InlineData(429, """{"statusCode":7}""", "Für diese Stunde")]
    [InlineData(415, """{"statusCode":9}""", "Solche Dateien")]
    [InlineData(500, """{"statusCode":42}""", "Fehler (500)")]
    [InlineData(502, "<html>Bad Gateway</html>", "gestört (502)")]
    [InlineData(200, """{"statusCode":0,"data":{"name":"a","url":"javascript:alert(1)","deletionToken":"b"}}""", "unverständlich")]
    [InlineData(200, """{"statusCode":0,"data":{"name":"a","url":"javascript:alert(1)","originalName":"a","size":1,"viewCount":0,"createdOn":"2027-01-01T10:00:00Z"}}""", "unverständlich")]
    public async Task Refusals_BecomeReadableMessages(int status, string answer, string expected)
    {
        (_status, _answer) = (status, answer);
        Assert.Contains(expected, (await Assert.ThrowsAsync<UploadException>(() => UploadAsync([1]))).Message);
    }

    [Fact]
    public async Task HopelessFiles_AreNotEvenSent()
    {
        Assert.Contains("leer", (await Assert.ThrowsAsync<UploadException>(() => UploadAsync([]))).Message);
        var tooBig = () => _uploads.UploadAsync(_host, "film.mp4", _host.MaxBytes + 1, _ => throw new InvalidOperationException(), _ => { }, default);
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
        var uploads = new FileUploads(_chat);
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

    public void Dispose()
    {
        _server.Close();
        _database.Dispose();
    }
}
