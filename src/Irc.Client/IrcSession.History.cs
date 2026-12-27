using Irc.Protocol;

namespace Irc.Client;

/// <param name="Complete">Falsch, wenn der Server abgelehnt oder nicht geantwortet hat.</param>
public sealed record HistoryPage(IReadOnlyList<TimelineEvent> Events, bool Complete);

// Batches und Verlauf vom Server (draft/chathistory)
public sealed partial class IrcSession
{
    private const string TargetsKey = "\0targets";
    private static readonly TimeSpan HistoryTimeout = TimeSpan.FromSeconds(30);

    private sealed record Batch(string Type, string Target, string? Parent, List<IrcMessage> Messages);
    private sealed record HistoryRequest(string Key, TaskCompletionSource<List<IrcMessage>?> Result);

    private readonly Dictionary<string, Batch> _batches = [];
    private bool _replaying;
    private readonly List<HistoryRequest> _historyRequests = [];

    public int HistoryLimit => Features.HistoryLimit is > 0 and < 200 and var limit ? limit : 200;

    // Mehrere Nachrichten können dieselbe Millisekunde tragen. Darum überlappen die Anfragen um eine;
    // was schon bekannt ist, überspringt die Datenbank.
    private static readonly TimeSpan Overlap = TimeSpan.FromMilliseconds(1);

    /// <summary>Neueste Nachrichten, auf Wunsch nur solche ab <paramref name="after"/>. Bekannte können dabei sein.</summary>
    public Task<HistoryPage> GetLatestHistoryAsync(string target, DateTime? after) =>
        GetHistoryAsync(target, "LATEST", target, after is { } time ? "timestamp=" + FormatTime(time - Overlap) : "*", HistoryLimit.ToString());

    /// <summary>Ältere Nachrichten bis einschließlich <paramref name="before"/>.</summary>
    public Task<HistoryPage> GetHistoryBeforeAsync(string target, DateTime before) =>
        GetHistoryAsync(target, "BEFORE", target, "timestamp=" + FormatTime(before + Overlap), HistoryLimit.ToString());

    /// <summary>Gespräche, in denen seit <paramref name="since"/> etwas passiert ist.</summary>
    public async Task<IReadOnlyList<string>> GetHistoryTargetsAsync(DateTime since)
    {
        var lines = await RequestAsync(TargetsKey, "TARGETS", "timestamp=" + FormatTime(since),
            "timestamp=" + FormatTime(DateTime.UtcNow.AddMinutes(1)), "100");
        return lines?.Where(m => m.Command == "CHATHISTORY" && m[0] == "TARGETS").Select(m => m[1]).ToList() ?? [];
    }

    private async Task<HistoryPage> GetHistoryAsync(string target, params string[] parameters)
    {
        var lines = await RequestAsync(Names.Fold(target), parameters);
        if (lines is null) return new([], false);
        return new([.. lines.Where(m => m.Command is "PRIVMSG" or "NOTICE" or "TAGMSG").SelectMany(ToTimeline)], true);
    }

    private async Task<List<IrcMessage>?> RequestAsync(string key, params string[] parameters)
    {
        if (!HasHistory) return null;
        var request = new HistoryRequest(key, new(TaskCreationOptions.RunContinuationsAsynchronously));
        lock (_historyRequests)
        {
            if (!Send("CHATHISTORY", parameters)) return null;
            _historyRequests.Add(request);
        }
        try { return await request.Result.Task.WaitAsync(HistoryTimeout); }
        catch (TimeoutException)
        {
            lock (_historyRequests) _historyRequests.Remove(request);
            return null;
        }
    }

    private bool CollectInBatch(IrcMessage message)
    {
        if (message.Command == "BATCH" || message.Tag("batch") is not { } id || !_batches.TryGetValue(id, out var batch)) return false;
        batch.Messages.Add(message);
        return true;
    }

    private async Task OnBatchAsync(IrcMessage message)
    {
        var id = message[0];
        if (id.Length < 2) return;
        if (id[0] == '+')
        {
            _batches[id[1..]] = new(message[1], message[2], message.Tag("batch"), []);
            return;
        }
        if (!_batches.Remove(id[1..], out var batch)) return;
        switch (batch.Type)
        {
            case "chathistory": CompleteHistory(Names.Fold(batch.Target), batch.Messages); break;
            case "draft/chathistory-targets": CompleteHistory(TargetsKey, batch.Messages); break;
            default:
                if (batch.Parent is not null && _batches.TryGetValue(batch.Parent, out var parent)) parent.Messages.AddRange(batch.Messages);
                // Andere Batches (z. B. netsplit) sind nur eine Klammer um normale Zeilen.
                else
                {
                    _replaying = batch.Type == "znc.in/playback";
                    try { foreach (var inner in batch.Messages) await ReceiveAsync(WithoutBatch(inner)); }
                    finally { _replaying = false; }
                }
                break;
        }
    }

    private static IrcMessage WithoutBatch(IrcMessage message) => new(message.Command, [.. message.Parameters])
    {
        Source = message.Source,
        Tags = message.Tags.Where(t => t.Key != "batch").ToDictionary(),
    };

    private void CompleteHistory(string key, List<IrcMessage>? lines)
    {
        HistoryRequest? request;
        lock (_historyRequests)
        {
            request = _historyRequests.FirstOrDefault(r => r.Key == key);
            if (request is not null) _historyRequests.Remove(request);
        }
        request?.Result.TrySetResult(lines);
    }

    private bool FailHistory(IrcMessage message)
    {
        string? key;
        lock (_historyRequests)
        {
            var mentioned = message.Parameters.Skip(2).Select(Names.Fold).ToHashSet();
            key = (_historyRequests.FirstOrDefault(r => mentioned.Contains(r.Key)) ?? _historyRequests.FirstOrDefault())?.Key;
        }
        if (key is null) return false;
        CompleteHistory(key, null);
        return true;
    }

    private void FailPendingHistory()
    {
        List<HistoryRequest> open;
        lock (_historyRequests)
        {
            open = [.. _historyRequests];
            _historyRequests.Clear();
        }
        foreach (var request in open) request.Result.TrySetResult(null);
    }
}
