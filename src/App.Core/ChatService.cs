using System.Collections.Immutable;
using Irc.Client;
using Irc.Protocol;
using Irc.Storage;

namespace App.Core;

/// <summary>
/// Verbindet Netzwerke, Verlauf und Oberfläche. Listen sind unveränderlich und damit überall lesbar;
/// geändert wird nur unter <see cref="_gate"/>.
/// </summary>
public sealed partial class ChatService : IAsyncDisposable
{
    private const string SettingsKey = "app";

    private readonly Lock _gate = new();
    private readonly ChatDatabase _database;
    private readonly ISecretStore _secrets;
    private bool _windowActive = true, _started, _disposed;

    /// <param name="defaults">Gilt, solange der Nutzer nichts eingestellt hat.</param>
    public ChatService(ChatDatabase database, ISecretStore secrets, AppSettings? defaults = null)
    {
        (_database, _secrets) = (database, secrets);
        Settings = database.GetSetting<AppSettings>(SettingsKey) ?? defaults ?? new();
        var buffers = database.GetBuffers().ToLookup(b => b.NetworkId);
        foreach (var record in database.GetNetworks())
        {
            var network = AddNetwork(record);
            foreach (var buffer in buffers[record.Id]) AddBuffer(network, buffer);
            EnsureServerBuffer(network);
        }
    }

    public AppSettings Settings { get; private set; }
    public ImmutableList<ChatNetwork> Networks { get; private set; } = [];
    public ChatBuffer? Active { get; private set; }

    /// <summary>Etwas Sichtbares außerhalb der Nachrichtenliste hat sich geändert. Kommt von beliebigen Threads und oft.</summary>
    public event Action? Changed;
    public event Action<ChatNotification>? NotificationRequested;

    public IEnumerable<ChatBuffer> AllBuffers => Networks.SelectMany(n => n.Buffers);
    public ChatBuffer? FindBuffer(long id) => AllBuffers.FirstOrDefault(b => b.Id == id);

    /// <summary>Verbindet beim ersten Aufruf; eine neu aufgebaute Oberfläche ändert nichts mehr.</summary>
    public void Start()
    {
        lock (_gate)
        {
            if (_started) return;
            _started = true;
        }
        foreach (var network in Networks.Where(n => n.Record.AutoConnect && n.Record.ParentId is null)) Connect(network);
    }

    public void UpdateSettings(AppSettings settings)
    {
        lock (_gate)
        {
            Settings = settings;
            _database.SetSetting(SettingsKey, settings);
            foreach (var network in Networks) RefreshMatcher(network);
        }
        Changed?.Invoke();
    }

    // ---- Netzwerke ----

    public string? GetPassword(ChatNetwork network) => _secrets.Get(SecretKey(network.Record));

    /// <param name="password">SASL-Passwort; null lässt es unverändert, leer löscht es.</param>
    /// <param name="channels">Channels, die beim Verbinden zusätzlich betreten werden.</param>
    public ChatNetwork SaveNetwork(NetworkRecord record, string? password, params IEnumerable<string> channels)
    {
        ChatNetwork network;
        lock (_gate)
        {
            var isNew = record.Id == 0;
            record = _database.SaveNetwork(record);
            try
            {
                if (password is not null) _secrets.Set(SecretKey(record), password.Length == 0 ? null : password);
            }
            catch (SecretStoreException) when (isNew)
            {
                _database.DeleteNetwork(record.Id); // sonst stünde es nach einem zweiten Versuch doppelt da
                throw;
            }
            network = Networks.Find(n => n.Id == record.Id) ?? AddNetwork(record);
            network.Record = record;
            EnsureServerBuffer(network);
            foreach (var channel in channels)
            {
                var buffer = GetBuffer(network, channel);
                buffer.Record = _database.SaveBuffer(buffer.Record with { AutoJoin = true });
            }
            RefreshMatcher(network);
        }
        Changed?.Invoke();
        return network;
    }

    public async Task RemoveNetworkAsync(ChatNetwork network)
    {
        foreach (var child in Networks.Where(n => n.Record.ParentId == network.Id)) await RemoveNetworkAsync(child);
        await DisconnectAsync(network);
        lock (_gate)
        {
            _database.DeleteNetwork(network.Id);
            try { if (network.Record.ParentId is null) _secrets.Set(SecretKey(network.Record), null); }
            catch (SecretStoreException) { } // löschen geht auch ohne Passwortspeicher
            Networks = Networks.Remove(network);
            if (Active?.Network == network) Active = null;
        }
        Changed?.Invoke();
    }

    public void Connect(ChatNetwork network)
    {
        lock (_gate)
        {
            if (network.Session is { } running)
            {
                if (network.State.State == ConnectionState.Waiting) running.RetryNow();
                if (network.State.State != ConnectionState.Failed) return;
                _ = running.DisposeAsync();
            }
            // Netzwerke eines Bouncers nutzen dessen Zugang.
            var access = network.Record.ParentId is { } parent ? Networks.Find(n => n.Id == parent)!.Record : network.Record;
            string? password = null;
            try { password = _secrets.Get(SecretKey(access)); }
            catch (SecretStoreException e) when (access.SaslUser is not null)
            {
                // Ohne Anmeldung beizutreten, würde z. B. den Hostnamen verraten.
                network.Session = null;
                network.State = new(ConnectionState.Failed, e.Message);
                Changed?.Invoke();
                return;
            }
            catch (SecretStoreException) { } // hier gibt es gar kein Passwort
            IrcSession? session = null;
            session = new(new()
            {
                Host = access.Host, Port = access.Port, Tls = access.Tls, TrustedFingerprint = access.TrustedFingerprint,
                Nick = access.Nick, UserName = access.UserName, RealName = access.RealName,
                SaslUser = access.SaslUser, SaslPassword = password, BouncerNetworkId = network.Record.BouncerNetworkId,
            }, e => Handle(network, session!, e));
            network.Session = session;
            session.Start(network.Buffers.Where(b => b.Record.AutoJoin).Select(b => KeyValuePair.Create(b.Name, b.Record.ChannelKey)));
        }
    }

    /// <summary>Das Gerät war im Ruhezustand oder hat ein anderes Netz.</summary>
    public void WakeUp()
    {
        foreach (var network in Networks) network.Session?.WakeUp();
    }

    public async Task DisconnectAsync(ChatNetwork network)
    {
        foreach (var child in Networks.Where(n => n.Record.ParentId == network.Id)) await DisconnectAsync(child);
        if (network.Session is not { } session) return;
        await session.DisposeAsync();
        lock (_gate) network.Session = null;
        Changed?.Invoke();
    }

    /// <summary>Dem gezeigten Zertifikat ab jetzt vertrauen und neu verbinden.</summary>
    public void TrustCertificate(ChatNetwork network, string fingerprint)
    {
        var owner = network.Record.ParentId is { } parent ? Networks.Find(n => n.Id == parent)! : network;
        SaveNetwork(owner.Record with { TrustedFingerprint = fingerprint }, null);
        Connect(network);
    }

    public async ValueTask DisposeAsync()
    {
        SaveReads();
        await Task.WhenAll(Networks.Select(n => n.Session?.DisposeAsync().AsTask() ?? Task.CompletedTask));
        lock (_gate) _disposed = true;
    }

    // ---- Fenster ----

    public void Activate(ChatBuffer? buffer)
    {
        lock (_gate)
        {
            if (Active == buffer) return;
            Active = buffer;
            if (_windowActive && buffer is not null) StartReading(buffer);
        }
        Changed?.Invoke();
    }

    public void SetWindowActive(bool active)
    {
        lock (_gate)
        {
            if (_windowActive == active) return;
            _windowActive = active;
            if (active && Active is { Unread: > 0 } buffer) StartReading(buffer);
        }
        Changed?.Invoke();
    }

    public void SetNotify(ChatBuffer buffer, NotifyLevel level)
    {
        lock (_gate) buffer.Record = _database.SaveBuffer(buffer.Record with { Notify = level });
        Changed?.Invoke();
    }

    /// <summary>Öffnet ein privates Gespräch.</summary>
    public ChatBuffer OpenQuery(ChatNetwork network, string nick)
    {
        ChatBuffer buffer;
        lock (_gate) buffer = GetBuffer(network, nick);
        Changed?.Invoke();
        return buffer;
    }

    /// <summary>Zeigt den Channel und betritt ihn, falls wir noch nicht drin sind.</summary>
    public void OpenChannel(ChatNetwork network, string name)
    {
        lock (_gate)
        {
            if (network.Session is not { State: ConnectionState.Connected } session) return;
            var buffer = GetBuffer(network, name);
            if (!buffer.IsActive) session.Join(name, buffer.Record.ChannelKey);
            Active = buffer;
        }
        Changed?.Invoke();
    }

    /// <summary>Verlässt den Channel und löscht das Fenster samt Verlauf.</summary>
    public void CloseBuffer(ChatBuffer buffer)
    {
        if (buffer.Kind == BufferKind.Server) return;
        lock (_gate)
        {
            if (buffer.Channel?.Joined == true && buffer.Network.Session is { } session && session.Part(buffer.Name))
                buffer.Network.Closing.Add(session.Names.Fold(buffer.Name));
            _database.DeleteBuffer(buffer.Id);
            buffer.Network.Buffers = buffer.Network.Buffers.Remove(buffer);
            if (Active == buffer) Active = null;
        }
        Changed?.Invoke();
    }

    public bool React(ChatBuffer buffer, ChatMessage message, string emoji)
    {
        if (message.MsgId is not { } id || buffer.Network.Session is not { } session) return false;
        var mine = message.Reactions.Any(r => r.Emoji == emoji && r.Nicks.Any(session.IsMe));
        return session.SendReaction(buffer.Name, id, emoji, !mine);
    }

    // ---- intern ----

    private static string SecretKey(NetworkRecord record) => $"network-{record.Id}";

    private ChatNetwork AddNetwork(NetworkRecord record)
    {
        var network = new ChatNetwork(record);
        RefreshMatcher(network);
        Networks = Networks.Add(network);
        return network;
    }

    private void EnsureServerBuffer(ChatNetwork network)
    {
        if (!network.Buffers.Exists(b => b.Kind == BufferKind.Server))
            AddBuffer(network, _database.SaveBuffer(new(0, network.Id, BufferKind.Server, "")));
    }

    private ChatBuffer AddBuffer(ChatNetwork network, BufferRecord record)
    {
        var buffer = new ChatBuffer(network, record, new(_database, record.Id));
        if (record.Kind != BufferKind.Server)
        {
            (buffer.FirstUnread, buffer.Unread, buffer.Highlights) = _database.GetUnread(record.Id, record.ReadTime);
            buffer.Log.OlderSource = () => LoadOlderAsync(buffer);
        }
        network.Buffers = [.. network.Buffers.Append(buffer).OrderBy(b => b.Kind).ThenBy(b => b.Name.TrimStart('#'), StringComparer.OrdinalIgnoreCase)];
        return buffer;
    }

    private ChatBuffer? FindBuffer(ChatNetwork network, string name) => name.Length == 0
        ? network.Server
        : network.Buffers.Find(b => b.Kind != BufferKind.Server && (network.Session?.Names.Equals(b.Name, name) ?? b.Name.Equals(name, StringComparison.OrdinalIgnoreCase)));

    /// <param name="readTime">Ab wann in einem neuen Fenster alles ungelesen ist.</param>
    private ChatBuffer GetBuffer(ChatNetwork network, string name, DateTime readTime = default)
    {
        if (FindBuffer(network, name) is { } known) return known;
        var kind = network.Session?.Features.IsChannel(name) ?? name.StartsWith('#') ? BufferKind.Channel : BufferKind.Query;
        return AddBuffer(network, _database.SaveBuffer(new(0, network.Id, kind, name) { ReadTime = readTime }));
    }

    private void RefreshMatcher(ChatNetwork network)
    {
        // Ist unser Nick noch belegt, heißen wir vorübergehend "max_". Angesprochen werden wir weiter als "max".
        var usual = network.Record.Nick;
        var isStandIn = usual.Length > 0 && network.Nick.StartsWith(usual, StringComparison.OrdinalIgnoreCase);
        network.Matcher = new(network.Nick, isStandIn ? Settings.HighlightWords.Append(usual) : Settings.HighlightWords);
    }

    private bool IsReading(ChatBuffer buffer) => _windowActive && Active == buffer;

    private void StartReading(ChatBuffer buffer)
    {
        buffer.MarkerId = buffer.Unread > 0 ? buffer.FirstUnread : null;
        buffer.MarkerCount = buffer.Unread;
        // Serverzeit statt eigener Uhr: Geht unsere vor, gälte Neues sonst als gelesen.
        MarkRead(buffer, buffer.Log.Last);
    }

    private void MarkRead(ChatBuffer buffer, DateTime time)
    {
        var hadUnread = buffer.Unread > 0;
        (buffer.Unread, buffer.Highlights) = (0, 0);
        if (time <= buffer.Record.ReadTime) return;
        buffer.Record = _database.SaveBuffer(buffer.Record with { ReadTime = time });
        // Andere Geräte am selben Bouncer sollen es auch wissen.
        if (hadUnread && buffer.Kind != BufferKind.Server) buffer.Network.Session?.MarkRead(buffer.Name, time);
    }
}
