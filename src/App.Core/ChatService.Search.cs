using Irc.Storage;

namespace App.Core;

public sealed record SearchResult(ChatBuffer Buffer, ChatMessage Message);

/// <param name="Words">Suchwörter ohne Filter, auch zum Hervorheben.</param>
public sealed record SearchQuery(string Words, string? Nick)
{
    /// <summary>"von:anna treffen" sucht "treffen" bei anna.</summary>
    public static SearchQuery Parse(string text)
    {
        var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).ToList();
        var filter = words.FindLast(w => w.StartsWith("von:", StringComparison.OrdinalIgnoreCase) && w.Length > 4);
        words.RemoveAll(w => w.StartsWith("von:", StringComparison.OrdinalIgnoreCase));
        return new(string.Join(' ', words), filter?[4..]);
    }
}

public sealed partial class ChatService
{
    /// <param name="within">Nur in diesem Fenster suchen, sonst überall.</param>
    public async Task<IReadOnlyList<SearchResult>> SearchAsync(SearchQuery query, ChatBuffer? within)
    {
        var hits = await Task.Run(() => _database.Search(query.Words, query.Nick, within?.Id));
        var buffers = AllBuffers.ToDictionary(b => b.Id);
        return [.. hits.Where(h => buffers.ContainsKey(h.BufferId)).Select(h => new SearchResult(buffers[h.BufferId], h.Message))];
    }

    public Task<long?> FindMessageAsync(ChatBuffer buffer, string msgId) => Task.Run(() => _database.FindByMsgId(buffer.Id, msgId));
}
