using Irc.Client;
using Irc.Storage;

namespace App.Core;

// Eingaben und Befehle
public sealed partial class ChatService
{
    public static readonly IReadOnlyList<(string Name, string Usage)> Commands =
    [
        ("join", "/join #channel [Schlüssel]"), ("part", "/part [Grund]"), ("msg", "/msg Nick Text"), ("query", "/query Nick"),
        ("me", "/me Aktion"), ("notice", "/notice Ziel Text"), ("nick", "/nick NeuerNick"), ("topic", "/topic [Thema]"),
        ("away", "/away [Grund]"), ("back", "/back"), ("whois", "/whois Nick"), ("invite", "/invite Nick"),
        ("kick", "/kick Nick [Grund]"), ("mode", "/mode [Modi]"), ("close", "/close"), ("raw", "/raw Zeile"),
    ];

    /// <summary>Verarbeitet eine Eingabe. Zurück kommt eine Fehlermeldung oder null.</summary>
    public string? Submit(ChatBuffer buffer, string input, string? replyTo = null)
    {
        var lines = input.ReplaceLineEndings("\n").Split('\n').Where(l => l.Trim().Length > 0).ToList();
        if (lines.Count == 0) return null;
        buffer.InputHistory.Remove(input);
        buffer.InputHistory.Add(input);
        if (buffer.InputHistory.Count > 100) buffer.InputHistory.RemoveAt(0);

        // "//" sendet einen Text, der mit "/" beginnt.
        if (lines.Count == 1 && lines[0].StartsWith('/') && !lines[0].StartsWith("//")) return Run(buffer, lines[0][1..]);
        if (buffer.Kind == BufferKind.Server) return "Hier gehen nur Befehle, zum Beispiel /join #channel";
        if (!buffer.IsActive) return buffer.Network.IsConnected ? "Du bist nicht in diesem Channel" : "Keine Verbindung";
        foreach (var line in lines)
        {
            if (!buffer.Network.Session!.SendText(buffer.Name, line.StartsWith("//") ? line[1..] : line, replyTo: replyTo)) return "Keine Verbindung";
            replyTo = null;
        }
        return null;
    }

    private string? Run(ChatBuffer buffer, string line)
    {
        var parts = line.Split(' ', 2, StringSplitOptions.TrimEntries);
        var rest = parts.Length > 1 ? parts[1] : "";
        var words = rest.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var first = words.ElementAtOrDefault(0) ?? "";
        var second = words.ElementAtOrDefault(1) ?? "";
        var name = parts[0].ToLowerInvariant();
        name = name switch { "j" => "join", "leave" => "part", "w" => "whois", "quote" => "raw", "m" => "msg", "q" => "query", _ => name };

        if (name == "close") { CloseBuffer(buffer); return null; }
        if (Commands.All(c => c.Name != name)) return $"Unbekannter Befehl /{parts[0]}";
        if (!buffer.Network.IsConnected || buffer.Network.Session is not { } session) return "Keine Verbindung";
        var usage = "So geht's: " + Commands.First(c => c.Name == name).Usage;
        var channel = buffer.Kind == BufferKind.Channel ? buffer.Name : null;

        switch (name)
        {
            case "join" when first.Length > 0:
                var target = session.Features.IsChannel(first) ? first : "#" + first;
                session.Join(target, second);
                lock (_gate)
                {
                    var joined = GetBuffer(buffer.Network, target);
                    if (second.Length > 0) joined.Record = _database.SaveBuffer(joined.Record with { ChannelKey = second });
                    Active = joined;
                }
                Changed?.Invoke();
                return null;
            case "part" when channel is not null: session.Part(channel, rest); return null;
            case "msg" when second.Length > 0: session.SendText(first, second); return null;
            case "query" when first.Length > 0:
                Activate(OpenQuery(buffer.Network, first));
                if (second.Length > 0) session.SendText(first, second);
                return null;
            case "me" when rest.Length > 0 && buffer.Kind != BufferKind.Server: session.SendText(buffer.Name, rest, TextKind.Action); return null;
            case "notice" when second.Length > 0: session.SendText(first, second, TextKind.Notice); return null;
            case "nick" when words.Length == 1: session.Send("NICK", first); return null;
            case "topic" when channel is not null:
                if (rest.Length > 0) session.Send("TOPIC", channel, rest); else session.Send("TOPIC", channel);
                return null;
            case "away": session.Send("AWAY", rest.Length > 0 ? rest : "Abwesend"); return null;
            case "back": session.Send("AWAY"); return null;
            case "whois" when first.Length > 0: session.Send("WHOIS", first); return null;
            case "invite" when first.Length > 0 && channel is not null: session.Send("INVITE", first, channel); return null;
            case "kick" when first.Length > 0 && channel is not null: session.Send("KICK", channel, first, second); return null;
            case "mode" when channel is not null: session.Send("MODE", [channel, .. rest.Split(' ', StringSplitOptions.RemoveEmptyEntries)]); return null;
            case "raw" when rest.Length > 0: return session.SendRaw(rest) ? null : "Ungültige Zeile";
            default: return usage;
        }
    }

    /// <summary>Vorschläge für die Tab-Vervollständigung: Befehle, Channels und Nicks.</summary>
    public IReadOnlyList<string> Complete(ChatBuffer buffer, string start, bool atLineStart)
    {
        if (start.Length == 0) return [];
        if (atLineStart && start[0] == '/')
            return [.. Commands.Where(c => c.Name.StartsWith(start[1..], StringComparison.OrdinalIgnoreCase)).Select(c => $"/{c.Name} ")];
        if (start[0] == '#')
            return [.. buffer.Network.Buffers.Where(b => b.Kind == BufferKind.Channel && b.Name.StartsWith(start, StringComparison.OrdinalIgnoreCase)).Select(b => b.Name + " ")];
        var nicks = buffer.Channel?.Members.Values.Select(m => m.Nick) ?? (buffer.Kind == BufferKind.Query ? [buffer.Name] : []);
        return [.. nicks.Where(n => n.StartsWith(start, StringComparison.OrdinalIgnoreCase) && n != buffer.Network.Nick)
            .Order(StringComparer.OrdinalIgnoreCase).Select(n => n + (atLineStart ? ": " : " "))];
    }
}
