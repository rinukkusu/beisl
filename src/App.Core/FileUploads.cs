namespace App.Core;

/// <summary>Ein Dienst, der Dateien annimmt und einen öffentlichen Link zurückgibt. Neue Anbieter kommen in <see cref="FileUploads.Hosts"/> dazu.</summary>
public interface IFileHost
{
    /// <summary>Wird angezeigt und in den Einstellungen gespeichert.</summary>
    string Name { get; }
    long MaxBytes { get; }
    /// <exception cref="UploadException">Der Dienst will die Datei nicht.</exception>
    Task<UploadedFile> UploadAsync(string fileName, Stream content, CancellationToken cancel);
    Task DeleteAsync(UploadedFile file, CancellationToken cancel);
}

/// <param name="DeleteKey">Womit der Anbieter die Datei wieder löscht.</param>
public sealed record UploadedFile(string Url, string DeleteKey);

/// <summary>Die Meldung ist für den Nutzer gedacht.</summary>
public sealed class UploadException(string message, Exception? inner = null) : Exception(message, inner);

public sealed class FileUploads(IReadOnlyList<IFileHost> hosts)
{
    public FileUploads() : this([new OhwTf()]) { }

    public IReadOnlyList<IFileHost> Hosts { get; } = hosts;

    /// <returns>Null, wenn Hochladen abgeschaltet ist oder es den Anbieter nicht mehr gibt.</returns>
    public IFileHost? Find(string? name) => Hosts.FirstOrDefault(h => h.Name == name);

    /// <param name="progress">Anteil von 0 bis 1, kommt von beliebigen Threads.</param>
    /// <exception cref="UploadException"/>
    /// <exception cref="OperationCanceledException">Der Nutzer hat abgebrochen.</exception>
    public static async Task<UploadedFile> UploadAsync(IFileHost host, string fileName, long size, Func<CancellationToken, Task<Stream>> open, Action<double> progress, CancellationToken cancel)
    {
        if (size == 0) throw new UploadException("Die Datei ist leer");
        if (size > host.MaxBytes) throw new UploadException($"Zu groß, {host.Name} nimmt höchstens {FormatSize(host.MaxBytes)}");
        return await TryAsync(host, async () =>
        {
            await using var content = new CountingStream(await open(cancel), read => progress(Math.Min(1, (double)read / size)));
            return await host.UploadAsync(fileName, content, cancel);
        }, cancel);
    }

    /// <exception cref="UploadException"/>
    public static Task DeleteAsync(IFileHost host, UploadedFile file, CancellationToken cancel) =>
        TryAsync(host, async () => { await host.DeleteAsync(file, cancel); return true; }, cancel);

    private static async Task<T> TryAsync<T>(IFileHost host, Func<Task<T>> action, CancellationToken cancel)
    {
        try { return await action(); }
        catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException && !cancel.IsCancellationRequested)
        {
            throw new UploadException($"Die Verbindung zu {host.Name} hat nicht geklappt", e);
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
