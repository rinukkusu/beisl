using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Irc.Storage;

/// <summary>Verlauf, Netzwerke und Einstellungen in einer SQLite-Datei. Von mehreren Threads nutzbar.</summary>
public sealed class ChatDatabase : IDisposable
{
    private const string Schema = """
        CREATE TABLE networks (
            id INTEGER PRIMARY KEY, name TEXT NOT NULL, host TEXT NOT NULL, port INTEGER NOT NULL, tls INTEGER NOT NULL,
            fingerprint TEXT, nick TEXT NOT NULL, user_name TEXT, real_name TEXT, sasl_user TEXT, auto_connect INTEGER NOT NULL,
            parent_id INTEGER REFERENCES networks(id) ON DELETE CASCADE, bouncer_network TEXT);
        CREATE TABLE buffers (
            id INTEGER PRIMARY KEY, network_id INTEGER NOT NULL REFERENCES networks(id) ON DELETE CASCADE, kind INTEGER NOT NULL,
            name TEXT NOT NULL, channel_key TEXT NOT NULL DEFAULT '', auto_join INTEGER NOT NULL DEFAULT 0,
            read_time INTEGER NOT NULL DEFAULT 0, notify INTEGER NOT NULL DEFAULT 0);
        CREATE INDEX buffers_network ON buffers(network_id);
        CREATE TABLE messages (
            id INTEGER PRIMARY KEY, buffer_id INTEGER NOT NULL REFERENCES buffers(id) ON DELETE CASCADE, time INTEGER NOT NULL,
            kind INTEGER NOT NULL, nick TEXT NOT NULL, text TEXT NOT NULL, msgid TEXT, reply_to TEXT,
            own INTEGER NOT NULL, highlight INTEGER NOT NULL);
        CREATE INDEX messages_order ON messages(buffer_id, time, id);
        CREATE UNIQUE INDEX messages_msgid ON messages(buffer_id, msgid) WHERE msgid IS NOT NULL;
        CREATE TABLE reactions (
            buffer_id INTEGER NOT NULL REFERENCES buffers(id) ON DELETE CASCADE, msgid TEXT NOT NULL, emoji TEXT NOT NULL,
            nick TEXT NOT NULL, PRIMARY KEY (buffer_id, msgid, emoji, nick)); -- Reihenfolge des Eintreffens = rowid
        CREATE TABLE settings (key TEXT PRIMARY KEY, value TEXT NOT NULL) WITHOUT ROWID;
        CREATE VIRTUAL TABLE messages_fts USING fts5(text, content='messages', content_rowid='id', tokenize='unicode61 remove_diacritics 2');
        CREATE TRIGGER messages_fts_insert AFTER INSERT ON messages WHEN new.kind <= 2 BEGIN
            INSERT INTO messages_fts(rowid, text) VALUES (new.id, new.text); END;
        CREATE TRIGGER messages_fts_delete AFTER DELETE ON messages WHEN old.kind <= 2 BEGIN
            INSERT INTO messages_fts(messages_fts, rowid, text) VALUES ('delete', old.id, old.text); END;
        PRAGMA user_version = 1;
        """;

    private const string MessageColumns =
        "m.id, m.time, m.kind, m.nick, m.text, m.msgid, m.reply_to, m.own, m.highlight, r.nick, substr(r.text, 1, 200)";
    private const string ReplyJoin = "LEFT JOIN messages r ON r.buffer_id = m.buffer_id AND r.msgid = m.reply_to";

    private readonly Lock _gate = new();
    private readonly SqliteConnection _connection;

    public ChatDatabase(string path)
    {
        _connection = new(new SqliteConnectionStringBuilder { DataSource = path, ForeignKeys = true, Pooling = false }.ToString());
        _connection.Open();
        Execute("PRAGMA journal_mode = WAL; PRAGMA synchronous = NORMAL;");
        using var transaction = _connection.BeginTransaction();
        switch (Scalar("PRAGMA user_version"))
        {
            case 0: Execute(Schema); break;
            case 1: break;
            case var version: throw new InvalidOperationException($"Die Datenbank stammt von einer neueren Version ({version})");
        }
        transaction.Commit();
    }

    public void Dispose()
    {
        lock (_gate) _connection.Dispose();
    }

    // ---- Netzwerke und Fenster ----

    public IReadOnlyList<NetworkRecord> GetNetworks()
    {
        lock (_gate) return Read("""
            SELECT id, name, host, port, tls, fingerprint, nick, user_name, real_name, sasl_user, auto_connect, parent_id, bouncer_network
            FROM networks ORDER BY id
            """, r => new NetworkRecord
        {
            Id = r.GetInt64(0), Name = r.GetString(1), Host = r.GetString(2), Port = r.GetInt32(3), Tls = r.GetBoolean(4),
            TrustedFingerprint = Text(r, 5), Nick = r.GetString(6), UserName = Text(r, 7), RealName = Text(r, 8), SaslUser = Text(r, 9),
            AutoConnect = r.GetBoolean(10), ParentId = r.IsDBNull(11) ? null : r.GetInt64(11), BouncerNetworkId = Text(r, 12),
        });
    }

    /// <summary>Legt an oder ändert; Id 0 bedeutet neu.</summary>
    public NetworkRecord SaveNetwork(NetworkRecord n)
    {
        lock (_gate)
        {
            var id = Scalar("""
                INSERT INTO networks VALUES ($id, $name, $host, $port, $tls, $print, $nick, $user, $real, $sasl, $auto, $parent, $bnc)
                ON CONFLICT(id) DO UPDATE SET name=$name, host=$host, port=$port, tls=$tls, fingerprint=$print, nick=$nick, user_name=$user,
                    real_name=$real, sasl_user=$sasl, auto_connect=$auto, parent_id=$parent, bouncer_network=$bnc
                RETURNING id
                """, ("$id", n.Id == 0 ? null : n.Id), ("$name", n.Name), ("$host", n.Host), ("$port", n.Port), ("$tls", n.Tls),
                ("$print", n.TrustedFingerprint), ("$nick", n.Nick), ("$user", n.UserName), ("$real", n.RealName), ("$sasl", n.SaslUser),
                ("$auto", n.AutoConnect), ("$parent", n.ParentId), ("$bnc", n.BouncerNetworkId));
            return n with { Id = id };
        }
    }

    public void DeleteNetwork(long id)
    {
        lock (_gate) Execute("DELETE FROM networks WHERE id = $id", ("$id", id));
    }

    public IReadOnlyList<BufferRecord> GetBuffers()
    {
        lock (_gate) return Read("SELECT id, network_id, kind, name, channel_key, auto_join, read_time, notify FROM buffers ORDER BY id",
            r => new BufferRecord(r.GetInt64(0), r.GetInt64(1), (BufferKind)r.GetInt32(2), r.GetString(3))
            {
                ChannelKey = r.GetString(4), AutoJoin = r.GetBoolean(5), ReadTime = FromMs(r.GetInt64(6)), Notify = (NotifyLevel)r.GetInt32(7),
            });
    }

    public BufferRecord SaveBuffer(BufferRecord b)
    {
        lock (_gate)
        {
            var id = Scalar("""
                INSERT INTO buffers VALUES ($id, $network, $kind, $name, $key, $join, $read, $notify)
                ON CONFLICT(id) DO UPDATE SET name=$name, channel_key=$key, auto_join=$join, read_time=$read, notify=$notify
                RETURNING id
                """, ("$id", b.Id == 0 ? null : b.Id), ("$network", b.NetworkId), ("$kind", (int)b.Kind), ("$name", b.Name),
                ("$key", b.ChannelKey), ("$join", b.AutoJoin), ("$read", ToMs(b.ReadTime)), ("$notify", (int)b.Notify));
            return b with { Id = id };
        }
    }

    public void DeleteBuffer(long id)
    {
        lock (_gate) Execute("DELETE FROM buffers WHERE id = $id", ("$id", id));
    }

    // ---- Nachrichten ----

    /// <summary>
    /// Speichert Nachrichten und überspringt schon bekannte. Zurück kommen nur die neuen.
    /// </summary>
    /// <param name="fromHistory">Auch ohne MsgId auf Dubletten prüfen, denn der Server schickt evtl. Bekanntes noch einmal.</param>
    public IReadOnlyList<ChatMessage> AddMessages(long bufferId, IReadOnlyList<ChatMessage> messages, bool fromHistory = false)
    {
        lock (_gate)
        {
            var added = new List<ChatMessage>(messages.Count);
            using var transaction = _connection.BeginTransaction();
            using var insert = Command("""
                INSERT OR IGNORE INTO messages (buffer_id, time, kind, nick, text, msgid, reply_to, own, highlight)
                SELECT $buffer, $time, $kind, $nick, $text, $msgid, $reply, $own, $highlight
                WHERE NOT $check OR NOT EXISTS
                    (SELECT 1 FROM messages WHERE buffer_id = $buffer AND time = $time AND nick = $nick AND text = $text AND kind = $kind)
                RETURNING id
                """);
            foreach (var m in messages)
            {
                insert.Parameters.Clear();
                AddParameters(insert, ("$buffer", bufferId), ("$time", ToMs(m.Time)), ("$kind", (int)m.Kind), ("$nick", m.Nick), ("$text", m.Text),
                    ("$msgid", m.MsgId), ("$reply", m.ReplyTo), ("$own", m.Own), ("$highlight", m.Highlight), ("$check", fromHistory));
                if (insert.ExecuteScalar() is long id) added.Add(m with { Id = id });
            }
            transaction.Commit();
            return added;
        }
    }

    public int CountMessages(long bufferId)
    {
        lock (_gate) return (int)Scalar("SELECT count(*) FROM messages WHERE buffer_id = $b", ("$b", bufferId));
    }

    /// <param name="total">Anzahl im Fenster; damit wird vom näheren Ende aus gezählt.</param>
    public IReadOnlyList<ChatMessage> GetRange(long bufferId, int start, int count, int total)
    {
        count = Math.Min(count, total - start);
        if (count <= 0) return [];
        var fromEnd = start > total / 2;
        var order = fromEnd ? "DESC" : "ASC";
        lock (_gate)
        {
            var messages = Read($"""
                SELECT {MessageColumns}
                FROM (SELECT id FROM messages WHERE buffer_id = $b ORDER BY time {order}, id {order} LIMIT $count OFFSET $skip) page
                JOIN messages m ON m.id = page.id {ReplyJoin} ORDER BY m.time, m.id
                """, ReadMessage, ("$b", bufferId), ("$count", count), ("$skip", fromEnd ? total - start - count : start));
            return AddReactions(bufferId, messages);
        }
    }

    /// <summary>Position im Fenster oder -1.</summary>
    public int IndexOf(long bufferId, long messageId)
    {
        lock (_gate)
        {
            return (int)Scalar("""
                SELECT coalesce((SELECT (SELECT count(*) FROM messages x WHERE x.buffer_id = $b AND (x.time, x.id) < (m.time, m.id))
                FROM messages m WHERE m.id = $id AND m.buffer_id = $b), -1)
                """, ("$b", bufferId), ("$id", messageId));
        }
    }

    public long? FindByMsgId(long bufferId, string msgId)
    {
        lock (_gate) return NullIfZero(Scalar("SELECT coalesce((SELECT id FROM messages WHERE buffer_id = $b AND msgid = $m), 0)", ("$b", bufferId), ("$m", msgId)));
    }

    /// <summary>Ungelesene Texte anderer: erste Nachricht, Anzahl und wie viele davon uns meinen.</summary>
    public (long? FirstId, int Count, int Highlights) GetUnread(long bufferId, DateTime readTime)
    {
        lock (_gate)
        {
            return Read("""
                SELECT count(*), coalesce(sum(highlight), 0), (SELECT id FROM messages WHERE buffer_id = $b AND time > $t AND kind <= 2 AND NOT own ORDER BY time, id LIMIT 1)
                FROM messages WHERE buffer_id = $b AND time > $t AND kind <= 2 AND NOT own
                """, r => (r.IsDBNull(2) ? (long?)null : r.GetInt64(2), r.GetInt32(0), r.GetInt32(1)), ("$b", bufferId), ("$t", ToMs(readTime)))[0];
        }
    }

    /// <summary>Zeit der ältesten und neuesten Nachricht mit Text; nur die kennt auch der Server.</summary>
    public (DateTime First, DateTime Last)? GetTextBounds(long bufferId)
    {
        lock (_gate)
        {
            return Read("SELECT min(time), max(time) FROM messages WHERE buffer_id = $b AND kind <= 2",
                r => r.IsDBNull(0) ? ((DateTime, DateTime)?)null : (FromMs(r.GetInt64(0)), FromMs(r.GetInt64(1))), ("$b", bufferId))[0];
        }
    }

    /// <summary>Wahr, wenn sich etwas geändert hat.</summary>
    public bool SetReaction(long bufferId, string msgId, string emoji, string nick, bool on)
    {
        lock (_gate)
        {
            return Execute(on
                ? "INSERT OR IGNORE INTO reactions VALUES ($b, $m, $e, $n)"
                : "DELETE FROM reactions WHERE buffer_id = $b AND msgid = $m AND emoji = $e AND nick = $n",
                ("$b", bufferId), ("$m", msgId), ("$e", emoji), ("$n", nick)) > 0;
        }
    }

    /// <summary>Volltextsuche, neueste zuerst. Wörter gelten als Anfang: "syst" findet "systemd".</summary>
    public IReadOnlyList<SearchHit> Search(string words, string? nick = null, long? bufferId = null, int limit = 100)
    {
        var query = ToFtsQuery(words);
        if (query.Length == 0 && string.IsNullOrEmpty(nick)) return [];
        var source = query.Length > 0 ? "messages_fts f JOIN messages m ON m.id = f.rowid" : "messages m";
        var where = new List<string> { "m.kind <= 2" };
        if (query.Length > 0) where.Add("messages_fts MATCH $q");
        if (!string.IsNullOrEmpty(nick)) where.Add("m.nick = $nick COLLATE NOCASE");
        if (bufferId is not null) where.Add("m.buffer_id = $b");
        lock (_gate)
        {
            return Read($"SELECT {MessageColumns}, m.buffer_id FROM {source} {ReplyJoin} WHERE {string.Join(" AND ", where)} ORDER BY m.time DESC, m.id DESC LIMIT $limit",
                r => new SearchHit(r.GetInt64(11), ReadMessage(r)), ("$q", query), ("$nick", nick), ("$b", bufferId), ("$limit", limit));
        }
    }

    // Jedes Wort in Anführungszeichen, damit Eingaben wie "c++" oder "AND" keine Suchsyntax sind.
    private static string ToFtsQuery(string words)
    {
        var query = new StringBuilder();
        foreach (var word in words.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            if (word.Any(char.IsLetterOrDigit)) query.Append('"').Append(word.Replace("\"", "\"\"")).Append("\"* ");
        return query.ToString();
    }

    // ---- Einstellungen ----

    public T? GetSetting<T>(string key) where T : class
    {
        lock (_gate)
        {
            var values = Read("SELECT value FROM settings WHERE key = $k", r => r.GetString(0), ("$k", key));
            return values.Count == 0 ? null : JsonSerializer.Deserialize<T>(values[0]);
        }
    }

    public void SetSetting<T>(string key, T value)
    {
        lock (_gate) Execute("INSERT OR REPLACE INTO settings VALUES ($k, $v)", ("$k", key), ("$v", JsonSerializer.Serialize(value)));
    }

    // ---- Hilfen ----

    private List<ChatMessage> AddReactions(long bufferId, List<ChatMessage> messages)
    {
        var ids = messages.Where(m => m.MsgId is not null).Select(m => m.MsgId!).ToList();
        if (ids.Count == 0) return messages;
        var reactions = Read("SELECT msgid, emoji, nick FROM reactions WHERE buffer_id = $b AND msgid IN (SELECT value FROM json_each($ids)) ORDER BY rowid",
                r => (MsgId: r.GetString(0), Emoji: r.GetString(1), Nick: r.GetString(2)), ("$b", bufferId), ("$ids", JsonSerializer.Serialize(ids)))
            .GroupBy(r => r.MsgId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<Reaction>)[.. g.GroupBy(r => r.Emoji).Select(e => new Reaction(e.Key, [.. e.Select(r => r.Nick)]))]);
        if (reactions.Count == 0) return messages;
        return [.. messages.Select(m => m.MsgId is not null && reactions.TryGetValue(m.MsgId, out var own) ? m with { Reactions = own } : m)];
    }

    private static ChatMessage ReadMessage(SqliteDataReader r) =>
        new(r.GetInt64(0), FromMs(r.GetInt64(1)), (MessageKind)r.GetInt32(2), r.GetString(3), r.GetString(4))
        {
            MsgId = Text(r, 5), ReplyTo = Text(r, 6), Own = r.GetBoolean(7), Highlight = r.GetBoolean(8), ReplyNick = Text(r, 9), ReplyText = Text(r, 10),
        };

    private static string? Text(SqliteDataReader r, int column) => r.IsDBNull(column) ? null : r.GetString(column);
    private static long? NullIfZero(long value) => value == 0 ? null : value;
    private static long ToMs(DateTime time) => time == default ? 0 : new DateTimeOffset(time.ToUniversalTime()).ToUnixTimeMilliseconds();
    private static DateTime FromMs(long ms) => DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime;

    private SqliteCommand Command(string sql, params (string, object?)[] parameters)
    {
        var command = _connection.CreateCommand();
        command.CommandText = sql;
        AddParameters(command, parameters);
        return command;
    }

    private static void AddParameters(SqliteCommand command, params (string Name, object? Value)[] parameters)
    {
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
    }

    private int Execute(string sql, params (string, object?)[] parameters)
    {
        using var command = Command(sql, parameters);
        return command.ExecuteNonQuery();
    }

    private long Scalar(string sql, params (string, object?)[] parameters)
    {
        using var command = Command(sql, parameters);
        return (long)command.ExecuteScalar()!;
    }

    private List<T> Read<T>(string sql, Func<SqliteDataReader, T> map, params (string, object?)[] parameters)
    {
        using var command = Command(sql, parameters);
        using var reader = command.ExecuteReader();
        var rows = new List<T>();
        while (reader.Read()) rows.Add(map(reader));
        return rows;
    }
}
