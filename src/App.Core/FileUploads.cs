using System.Collections.Immutable;

namespace App.Core;

/// <summary>Ein Dienst, der Dateien annimmt und einen öffentlichen Link zurückgibt. Neue Anbieter kommen in <see cref="FileUploads.Hosts"/> dazu.</summary>
public interface IFileHost
{
    /// <summary>Wird angezeigt und in den Einstellungen gespeichert.</summary>
    string Name { get; }
    long MaxBytes { get; }
    /// <summary>Könnte das eine Datei bei diesem Dienst sein?</summary>
    bool IsLink(string url);
    /// <param name="key">Unter diesem Schlüssel findet der Dienst die Datei später wieder.</param>
    /// <exception cref="UploadException">Der Dienst will die Datei nicht.</exception>
    Task<UploadedFile> UploadAsync(string fileName, Stream content, string key, CancellationToken cancel);
    Task<IReadOnlyList<UploadedFile>> ListAsync(string key, CancellationToken cancel);
    Task DeleteAsync(UploadedFile file, string key, CancellationToken cancel);
}

/// <param name="Host">Name des Anbieters.</param>
/// <param name="Id">Wie die Datei dort heißt.</param>
/// <param name="Name">Wie sie beim Hochladen hieß.</param>
public sealed record UploadedFile(string Host, string Id, string Url, string Name, long Size, DateTime Time, long Views);

/// <summary>Die Meldung ist für den Nutzer gedacht.</summary>
public sealed class UploadException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Lädt Dateien hoch und kennt die eigenen. Die Liste führt der Anbieter, hier liegt nur der Schlüssel dazu.</summary>
public sealed class FileUploads(ChatService chat, IReadOnlyList<IFileHost> hosts)
{
    private static readonly TimeSpan LookUpDelay = TimeSpan.FromMilliseconds(300);

    private readonly Lock _gate = new();
    private readonly HashSet<string> _asked = [], _wanted = [];
    private ImmutableDictionary<string, UploadedFile> _files = ImmutableDictionary<string, UploadedFile>.Empty;
    private bool _lookingUp;

    public FileUploads(ChatService chat) : this(chat, [new OhwTf()]) { }

    public IReadOnlyList<IFileHost> Hosts { get; } = hosts;

    /// <summary>Die eigenen Dateien, soweit schon geladen, neueste zuerst.</summary>
    public IReadOnlyList<UploadedFile> Files => [.. _files.Values.OrderByDescending(f => f.Time)];

    /// <summary>Die Liste hat sich geändert. Kommt von beliebigen Threads.</summary>
    public event Action? Changed;
    /// <summary>Die Datei mit dieser Adresse gibt es nicht mehr.</summary>
    public event Action<string>? Deleted;

    /// <returns>Null, wenn Hochladen abgeschaltet ist oder es den Anbieter nicht mehr gibt.</returns>
    public IFileHost? Find(string? name) => Hosts.FirstOrDefault(h => h.Name == name);

    public UploadedFile? FindFile(string url) => _files.GetValueOrDefault(url);

    public string? GetKey(IFileHost host) => chat.Settings.FileKeys.GetValueOrDefault(host.Name);

    /// <param name="progress">Anteil von 0 bis 1, kommt von beliebigen Threads.</param>
    /// <exception cref="UploadException"/>
    /// <exception cref="OperationCanceledException">Der Nutzer hat abgebrochen.</exception>
    public async Task<UploadedFile> UploadAsync(IFileHost host, string fileName, long size, Func<CancellationToken, Task<Stream>> open, Action<double> progress, CancellationToken cancel)
    {
        if (size == 0) throw new UploadException("Die Datei ist leer");
        if (size > host.MaxBytes) throw new UploadException($"Zu groß, {host.Name} nimmt höchstens {FormatSize(host.MaxBytes)}");
        var key = GetOrCreateKey(host);
        var file = await TryAsync(host, async () =>
        {
            await using var content = new CountingStream(await open(cancel), read => progress(Math.Min(1, (double)read / size)));
            return await host.UploadAsync(fileName, content, key, cancel);
        }, cancel);
        lock (_gate) _files = _files.SetItem(file.Url, file);
        Changed?.Invoke();
        return file;
    }

    /// <exception cref="UploadException"/>
    public async Task DeleteAsync(UploadedFile file, CancellationToken cancel = default)
    {
        if (Find(file.Host) is not { } host || GetKey(host) is not { } key) throw new UploadException($"{file.Host} ist nicht mehr eingerichtet");
        await TryAsync(host, async () => { await host.DeleteAsync(file, key, cancel); return true; }, cancel);
        lock (_gate) _files = _files.Remove(file.Url);
        Deleted?.Invoke(file.Url);
        Changed?.Invoke();
    }

    /// <summary>Holt die Liste neu, auch mit dem, was von anderen Geräten mit demselben Schlüssel kam.</summary>
    /// <exception cref="UploadException"/>
    public async Task LoadAsync(CancellationToken cancel = default)
    {
        foreach (var host in Hosts)
            if (GetKey(host) is { } key) await LoadAsync(host, key, cancel);
    }

    /// <summary>Zeigt ab jetzt die Dateien zu einem Schlüssel von einem anderen Gerät.</summary>
    /// <param name="key">Leer erzeugt einen neuen.</param>
    /// <exception cref="UploadException">Der Anbieter nimmt ihn nicht, es bleibt beim bisherigen.</exception>
    public async Task UseKeyAsync(IFileHost host, string key, CancellationToken cancel = default)
    {
        key = KeyPhrase.Tidy(key);
        if (key.Length == 0) key = KeyPhrase.Create();
        if (key.Any(c => c is <= ' ' or > '~')) throw new UploadException("Das ist kein Schlüssel");
        await LoadAsync(host, key, cancel, adopt: true);
    }

    /// <summary>
    /// Ein Link aus einer eigenen Nachricht. Ist er noch nicht bekannt, wird bald einmal nachgesehen,
    /// für alle bis dahin gefragten gemeinsam; kommt dabei etwas heraus, folgt <see cref="Changed"/>.
    /// </summary>
    public void LookUp(string url)
    {
        if (!chat.Settings.FileKeys.Keys.Any(name => Find(name)?.IsLink(url) == true)) return;
        lock (_gate)
        {
            if (_files.ContainsKey(url) || _asked.Contains(url) || !_wanted.Add(url) || _lookingUp) return;
            _lookingUp = true;
        }
        _ = LookUpAsync();
    }

    private async Task LookUpAsync()
    {
        while (true)
        {
            await Task.Delay(LookUpDelay);
            lock (_gate)
            {
                _wanted.ExceptWith(_files.Keys);
                if (_wanted.Count == 0) { _lookingUp = false; return; }
                _asked.UnionWith(_wanted);
                _wanted.Clear();
            }
            try { await LoadAsync(); }
            catch (UploadException)
            {
                // Gerade nicht erreichbar: beim nächsten Anzeigen noch einmal fragen.
                lock (_gate) { _asked.Clear(); _wanted.Clear(); _lookingUp = false; }
                return;
            }
        }
    }

    private async Task LoadAsync(IFileHost host, string key, CancellationToken cancel, bool adopt = false)
    {
        var before = _files;
        var listed = await TryAsync(host, () => host.ListAsync(key, cancel), cancel);
        lock (_gate)
        {
            if (adopt)
            {
                if (GetKey(host) != key) before = _files; // was inzwischen dazukam, gehört zum alten Schlüssel
                chat.UpdateSettings(chat.Settings with { FileKeys = new Dictionary<string, string>(chat.Settings.FileKeys) { [host.Name] = key } });
                _asked.Clear();
            }
            else if (GetKey(host) != key) return; // inzwischen gilt ein anderer
            // Was während der Anfrage hochgeladen oder gelöscht wurde, weiß die Antwort evtl. noch nicht.
            var added = _files.Values.Where(f => f.Host == host.Name && !before.ContainsKey(f.Url));
            var gone = before.Keys.Where(url => !_files.ContainsKey(url)).ToHashSet();
            _files = _files.RemoveRange(_files.Values.Where(f => f.Host == host.Name).Select(f => f.Url))
                .SetItems(listed.Where(f => !gone.Contains(f.Url)).Concat(added).Select(f => KeyValuePair.Create(f.Url, f)));
        }
        Changed?.Invoke();
    }

    /// <summary>Wer keinen eigenen Schlüssel eingetragen hat, bekommt einen.</summary>
    public string GetOrCreateKey(IFileHost host)
    {
        lock (_gate)
        {
            if (GetKey(host) is { } known) return known;
            var key = KeyPhrase.Create();
            chat.UpdateSettings(chat.Settings with { FileKeys = new Dictionary<string, string>(chat.Settings.FileKeys) { [host.Name] = key } });
            return key;
        }
    }

    private static async Task<T> TryAsync<T>(IFileHost host, Func<Task<T>> action, CancellationToken cancel)
    {
        try { return await action(); }
        catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException && !cancel.IsCancellationRequested)
        {
            throw new UploadException($"Die Verbindung zu {host.Name} hat nicht geklappt", e);
        }
        catch (Exception e) when (e is System.Text.Json.JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            throw new UploadException($"Die Antwort von {host.Name} ist unverständlich", e);
        }
    }

    public static string FormatSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} Bytes",
        < 1024 * 1024 => $"{bytes / 1024.0:0} KB",
        _ => $"{bytes / 1024.0 / 1024:0.#} MB",
    };

    private sealed class CountingStream(Stream inner, Action<long> onRead) : Stream
    {
        private long _read;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _read; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => Count(inner.Read(buffer, offset, count));
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancel = default) => Count(await inner.ReadAsync(buffer, cancel));
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancel) => ReadAsync(buffer.AsMemory(offset, count), cancel).AsTask();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { if (disposing) inner.Dispose(); base.Dispose(disposing); }

        private int Count(int read)
        {
            if (read > 0) onRead(_read += read);
            return read;
        }
    }
}
