using Irc.Storage;

namespace App.Core;

public enum LogChange
{
    /// <summary>Nur am Ende kam etwas dazu.</summary>
    Appended,
    /// <summary>Vorhandenes hat sich geändert oder etwas kam mittendrin dazu.</summary>
    Rewritten,
}

/// <summary>Verlauf eines Fensters, zeitlich geordnet und über die Position ansprechbar.</summary>
public interface IMessageLog
{
    int Count { get; }
    event Action<LogChange>? Changed;
    ValueTask<IReadOnlyList<ChatMessage>> GetRangeAsync(int start, int count);
    ValueTask<int> IndexOfAsync(long messageId);
    /// <summary>Ältere Nachrichten vom Server holen. Falsch, wenn es keine gibt.</summary>
    Task<bool> LoadOlderAsync();
}

public sealed class BufferLog : IMessageLog
{
    private readonly ChatDatabase _database;
    private readonly long _bufferId;
    private DateTime _last;
    private volatile int _count;

    public BufferLog(ChatDatabase database, long bufferId)
    {
        (_database, _bufferId) = (database, bufferId);
        _count = database.CountMessages(bufferId);
        if (_count > 0) _last = database.GetRange(bufferId, _count - 1, 1, _count)[0].Time;
    }

    public int Count => _count;
    /// <summary>Zeit der neuesten Nachricht nach der Uhr des Servers.</summary>
    internal DateTime Last => _last;
    public event Action<LogChange>? Changed;
    internal Func<Task<bool>>? OlderSource { get; set; }

    // SQLite arbeitet synchron, darum nicht auf dem Thread der Oberfläche.
    public async ValueTask<IReadOnlyList<ChatMessage>> GetRangeAsync(int start, int count) =>
        await Task.Run(() => _database.GetRange(_bufferId, start, count, _count));

    public async ValueTask<int> IndexOfAsync(long messageId) => await Task.Run(() => _database.IndexOf(_bufferId, messageId));

    public Task<bool> LoadOlderAsync() => OlderSource?.Invoke() ?? Task.FromResult(false);

    internal IReadOnlyList<ChatMessage> Add(IReadOnlyList<ChatMessage> messages, bool fromHistory = false)
    {
        var added = _database.AddMessages(_bufferId, messages, fromHistory);
        if (added.Count == 0) return added;
        var atEnd = added.All(m => m.Time >= _last);
        _count += added.Count;
        _last = added.Max(m => m.Time) is var newest && newest > _last ? newest : _last;
        Changed?.Invoke(atEnd ? LogChange.Appended : LogChange.Rewritten);
        return added;
    }

    internal void Touch() => Changed?.Invoke(LogChange.Rewritten);
}
