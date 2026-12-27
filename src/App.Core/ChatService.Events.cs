using Irc.Client;
using Irc.Storage;

namespace App.Core;

// Ereignisse der Verbindungen
public sealed partial class ChatService
{
    private const int MaxHistoryPages = 10;

    private void Handle(ChatNetwork network, IrcSession session, IrcEvent e)
    {
        lock (_gate)
        {
            // Nachzügler einer alten Verbindung
            if (_disposed || (network.Session is not null && network.Session != session)) return;
            switch (e)
            {
                case StateChanged state: OnState(network, session, state); break;
                case TimelineEvent item: OnTimeline(network, item); break;
                case OwnNickChanged: RefreshMatcher(network); break;
                case ChannelJoined joined: OnJoined(network, session, joined.Channel); break;
                case ChannelParted parted when network.Closing.Remove(session.Names.Fold(parted.Name)): break;
                case ChannelParted parted when FindBuffer(network, parted.Name) is { } buffer:
                    buffer.Record = _database.SaveBuffer(buffer.Record with { AutoJoin = false });
                    break;
                case PeerRenamed renamed when FindBuffer(network, renamed.OldNick) is { Kind: BufferKind.Query } query
                    && (FindBuffer(network, renamed.NewNick) is null || session.Names.Equals(renamed.OldNick, renamed.NewNick)):
                    query.Record = _database.SaveBuffer(query.Record with { Name = renamed.NewNick });
                    AddLine(query, MessageKind.Nick, renamed.OldNick, renamed.NewNick);
                    break;
                case ServerText text: OnServerText(network, text); break;
                case ReadMarkerReceived marker when FindBuffer(network, marker.Target) is { } buffer: OnReadMarker(buffer, marker.Time); break;
                case BouncerNetworkChanged changed: OnBouncerNetwork(network, changed); break;
            }
        }
        Changed?.Invoke();
    }

    private void OnState(ChatNetwork network, IrcSession session, StateChanged state)
    {
        var before = network.State;
        network.State = state;
        switch (state.State)
        {
            case ConnectionState.Connected:
                AddLine(network.Server, MessageKind.Info, "", "Verbunden");
                if (session.HasHistory) _ = SyncQueriesAsync(network, session, LastActivity(network));
                break;
            case ConnectionState.Failed:
                AddLine(network.Server, MessageKind.Error, "", state.Detail ?? "Verbindung fehlgeschlagen");
                break;
            // Bei wiederholten Versuchen nicht jedes Mal dieselbe Zeile.
            case ConnectionState.Waiting when before.State != ConnectionState.Waiting && state.Detail != _lastDetail.GetValueOrDefault(network.Id):
                AddLine(network.Server, MessageKind.Error, "", state.Detail ?? "Verbindung getrennt");
                break;
        }
        if (state.State == ConnectionState.Connected) _lastDetail.Remove(network.Id);
        else if (state.Detail is not null) _lastDetail[network.Id] = state.Detail;
    }

    private readonly Dictionary<long, string> _lastDetail = [];

    private void OnJoined(ChatNetwork network, IrcSession session, IrcChannel channel)
    {
        network.Closing.Remove(session.Names.Fold(channel.Name));
        var buffer = GetBuffer(network, channel.Name);
        buffer.Channel = channel;
        if (!buffer.Record.AutoJoin || buffer.Name != channel.Name)
            buffer.Record = _database.SaveBuffer(buffer.Record with { AutoJoin = true, Name = channel.Name });
        // Letzten Stand jetzt merken: Gleich kommen schon neue Nachrichten.
        if (session.HasHistory) _ = SyncAsync(buffer, session, _database.GetTextBounds(buffer.Id)?.Last);
    }

    private void OnTimeline(ChatNetwork network, TimelineEvent item)
    {
        // Bis der Server das Verlassen bestätigt, kommen noch Nachrichten.
        if (network.Closing.Count > 0 && network.Closing.Contains(network.Session!.Names.Fold(item.Target))) return;
        if (item is ReactionReceived reaction)
        {
            if (FindBuffer(network, item.Target) is { } target && Apply(target, reaction)) target.Log.Touch();
            return;
        }
        // Hinweise von Diensten und Servern öffnen kein eigenes Fenster.
        var buffer = item is TextReceived { Kind: TextKind.Notice, Own: false } && FindBuffer(network, item.Target) is null
            ? network.Server : GetBuffer(network, item.Target, item.Time.AddMilliseconds(-1));
        if (item is TextReceived { Own: true, Replayed: false }) buffer.LastOwn = DateTime.UtcNow;
        // Schaut man auf einem anderen Gerät Infos an, bekommt der Bouncer die Antwort und schickt sie auch hierher.
        else if (item is TextReceived { Kind: TextKind.Notice, Replayed: false } && buffer.Kind == BufferKind.Query && network.Session!.SharesConnection
            && item.From.Nick.ToLowerInvariant() is "nickserv" or "chanserv" && DateTime.UtcNow - buffer.LastOwn > TimeSpan.FromMinutes(1))
            buffer = network.Server;
        // "/msg chanserv" öffnet ein Fenster in unserer Schreibweise, die richtige kennen wir erst jetzt.
        if (buffer.Kind == BufferKind.Query && item is TextReceived { Own: false } && buffer.Name != item.From.Nick && network.Session!.Names.Equals(buffer.Name, item.From.Nick))
            buffer.Record = _database.SaveBuffer(buffer.Record with { Name = item.From.Nick });
        if (ToMessage(network, buffer, item) is not { } message) return;
        foreach (var added in buffer.Log.Add([message], fromHistory: item.Replayed)) Count(buffer, added, notify: true);
    }

    private static readonly Dictionary<ActivityKind, MessageKind> ActivityKinds = new()
    {
        [ActivityKind.Join] = MessageKind.Join, [ActivityKind.Part] = MessageKind.Part, [ActivityKind.Quit] = MessageKind.Quit,
        [ActivityKind.Kick] = MessageKind.Kick, [ActivityKind.Nick] = MessageKind.Nick, [ActivityKind.Topic] = MessageKind.Topic,
        [ActivityKind.Mode] = MessageKind.Mode,
    };

    private static ChatMessage? ToMessage(ChatNetwork network, ChatBuffer buffer, TimelineEvent item) => item switch
    {
        TextReceived t => new(0, t.Time, (MessageKind)(int)t.Kind, t.From.Nick, t.Text)
        {
            MsgId = t.MsgId, ReplyTo = t.ReplyTo, Own = t.Own,
            Highlight = !t.Own && buffer.Kind != BufferKind.Server && network.Matcher.IsMatch(PlainText.Strip(t.Text)),
        },
        ActivityReceived { Kind: ActivityKind.Kick } a => new(0, a.Time, MessageKind.Kick, a.Subject,
            $"wurde von {a.From.Nick} entfernt" + (a.Reason.Length > 0 ? $" ({a.Reason})" : "")),
        ActivityReceived a => new(0, a.Time, ActivityKinds[a.Kind], a.From.Nick, a.Subject.Length > 0 ? a.Subject : a.Reason),
        _ => null,
    };

    private void Count(ChatBuffer buffer, ChatMessage message, bool notify)
    {
        if (!message.IsText || buffer.Kind == BufferKind.Server) return;
        if (message.Own || IsReading(buffer))
        {
            // Wer schreibt, hat gelesen.
            if (message.Own && !IsReading(buffer) && !notify) return;
            MarkReadLocally(buffer, message.Time);
            return;
        }
        if (!notify && message.Time <= buffer.Record.ReadTime) return;
        if (buffer.Unread++ == 0 || (!notify && buffer.FirstUnread is null)) buffer.FirstUnread = message.Id;
        if (message.Highlight) buffer.Highlights++;
        if (!notify || buffer.Notify == NotifyLevel.Mute || Settings.Notify == NotifyMode.Nothing) return;
        if (message.Highlight || buffer.Kind == BufferKind.Query || buffer.Notify == NotifyLevel.All || Settings.Notify == NotifyMode.Everything)
        {
            var title = buffer.Kind == BufferKind.Query ? message.Nick : $"{message.Nick} in {buffer.Name}";
            NotificationRequested?.Invoke(new(buffer.Id, title, message.Nick, PlainText.Strip(message.Text)));
        }
    }

    // Während man mitliest, nicht bei jeder Nachricht dem Server Bescheid geben und die Datei schreiben.
    private void MarkReadLocally(ChatBuffer buffer, DateTime time)
    {
        (buffer.Unread, buffer.Highlights) = (0, 0);
        if (time > buffer.Record.ReadTime) buffer.Record = buffer.Record with { ReadTime = time };
        if (!_unsavedReads.Add(buffer) || _unsavedReads.Count > 1) return;
        _ = Task.Delay(ReadSaveDelay).ContinueWith(_ => SaveReads(), TaskScheduler.Default);
    }

    private static readonly TimeSpan ReadSaveDelay = TimeSpan.FromSeconds(2);
    private readonly HashSet<ChatBuffer> _unsavedReads = [];

    private void SaveReads()
    {
        lock (_gate)
        {
            if (_disposed) return;
            foreach (var buffer in _unsavedReads.Where(b => b.Network.Buffers.Contains(b)))
            {
                _database.SaveBuffer(buffer.Record);
                buffer.Network.Session?.MarkRead(buffer.Name, buffer.Record.ReadTime);
            }
            _unsavedReads.Clear();
        }
    }

    private void OnReadMarker(ChatBuffer buffer, DateTime time)
    {
        if (time <= buffer.Record.ReadTime) return;
        buffer.Record = _database.SaveBuffer(buffer.Record with { ReadTime = time });
        (buffer.FirstUnread, buffer.Unread, buffer.Highlights) = _database.GetUnread(buffer.Id, time);
    }

    private void OnServerText(ChatNetwork network, ServerText text)
    {
        var buffer = (text.Target is { } target ? FindBuffer(network, target) : null)
            ?? (text.Reply && Active?.Network == network ? Active : network.Server);
        AddLine(buffer, text.Error ? MessageKind.Error : MessageKind.Info, "", text.Text);
    }

    private static void AddLine(ChatBuffer buffer, MessageKind kind, string nick, string text) =>
        buffer.Log.Add([new(0, DateTime.UtcNow, kind, nick, text)]);

    private bool Apply(ChatBuffer buffer, ReactionReceived r) => _database.SetReaction(buffer.Id, r.MsgId, r.Emoji, r.From.Nick, r.Added);

    // ---- Verlauf vom Server ----

    private DateTime LastActivity(ChatNetwork network)
    {
        var last = network.Buffers.Where(b => b.Kind != BufferKind.Server).Select(b => _database.GetTextBounds(b.Id)?.Last).Max();
        return last ?? DateTime.UtcNow.AddDays(-7);
    }

    /// <summary>Private Gespräche, die während unserer Abwesenheit weitergingen.</summary>
    private async Task SyncQueriesAsync(ChatNetwork network, IrcSession session, DateTime since)
    {
        foreach (var name in await session.GetHistoryTargetsAsync(since))
        {
            if (session.Features.IsChannel(name)) continue; // Channels kommen beim Beitreten dran.
            ChatBuffer buffer;
            lock (_gate)
            {
                if (network.Session != session) return;
                buffer = GetBuffer(network, name, since);
            }
            await SyncAsync(buffer, session, since);
        }
    }

    private async Task SyncAsync(ChatBuffer buffer, IrcSession session, DateTime? after)
    {
        var page = await session.GetLatestHistoryAsync(buffer.Name, after);
        // Beim allerersten Beitritt ist der alte Verlauf nicht "ungelesen".
        AddHistory(buffer, page.Events, alreadyRead: after is null);
        // Mehr verpasst, als auf eine Seite passt: rückwärts weiter bis zum bekannten Stand.
        for (var i = 1; after is not null && i < MaxHistoryPages && page.Events.Count >= session.HistoryLimit; i++)
        {
            page = await session.GetHistoryBeforeAsync(buffer.Name, page.Events[0].Time);
            AddHistory(buffer, [.. page.Events.Where(e => e.Time >= after)]);
            if (page.Events.Count > 0 && page.Events[0].Time < after) break;
        }
        Changed?.Invoke();
    }

    private async Task<bool> LoadOlderAsync(ChatBuffer buffer)
    {
        if (buffer.HistoryExhausted || buffer.Network.Session is not { HasHistory: true } session) return false;
        var before = _database.GetTextBounds(buffer.Id)?.First ?? DateTime.UtcNow;
        var page = await session.GetHistoryBeforeAsync(buffer.Name, before);
        var added = AddHistory(buffer, page.Events);
        if (page.Complete && added == 0) buffer.HistoryExhausted = true;
        return added > 0;
    }

    private int AddHistory(ChatBuffer buffer, IReadOnlyList<TimelineEvent> events, bool alreadyRead = false)
    {
        if (events.Count == 0) return 0;
        lock (_gate)
        {
            if (!buffer.Network.Buffers.Contains(buffer)) return 0; // inzwischen geschlossen
            var reactions = events.OfType<ReactionReceived>().Count(r => Apply(buffer, r));
            var messages = events.Select(e => ToMessage(buffer.Network, buffer, e)).OfType<ChatMessage>().ToList();
            var added = buffer.Log.Add(messages, fromHistory: true);
            if (alreadyRead)
            {
                if (events[^1].Time > buffer.Record.ReadTime) buffer.Record = _database.SaveBuffer(buffer.Record with { ReadTime = events[^1].Time });
            }
            else foreach (var message in added) Count(buffer, message, notify: false);
            if (reactions > 0) buffer.Log.Touch();
            return added.Count;
        }
    }

    // ---- Bouncer ----

    private void OnBouncerNetwork(ChatNetwork bouncer, BouncerNetworkChanged changed)
    {
        if (bouncer.Record.BouncerNetworkId is not null) return;
        var known = Networks.Find(n => n.Record.ParentId == bouncer.Id && n.Record.BouncerNetworkId == changed.Id);
        if (changed.Attributes is null)
        {
            // Am Bouncer gelöscht: trennen, aber den Verlauf behalten.
            if (known is not null) _ = Task.Run(() => DisconnectAsync(known));
            return;
        }
        var name = changed.Attributes.GetValueOrDefault("name") is { Length: > 0 } given ? given
            : changed.Attributes.GetValueOrDefault("host") ?? known?.Name ?? changed.Id;
        if (known is null)
        {
            known = AddNetwork(_database.SaveNetwork(bouncer.Record with { Id = 0, Name = name, ParentId = bouncer.Id, BouncerNetworkId = changed.Id }));
            EnsureServerBuffer(known);
        }
        else if (known.Name != name && changed.Attributes.ContainsKey("name"))
        {
            known.Record = _database.SaveNetwork(known.Record with { Name = name });
        }
        if (known.Session is null) Connect(known);
    }
}
