using System.Text.RegularExpressions;
using Irc.Client;

namespace App.Core;

public enum ChannelOrder { MostUsers, FewestUsers, NameAscending, NameDescending }

/// <summary>Die öffentlichen Channels eines Netzwerks. Bleibt gemerkt, weil große Netze dafür eine Weile brauchen.</summary>
public sealed partial class ChannelDirectory
{
    private readonly Lock _gate = new();
    private Task? _loading;

    public IReadOnlyList<ListedChannel> Channels { get; private set; } = [];
    /// <summary>Null, solange es noch keine Liste gibt.</summary>
    public DateTime? LoadedAt { get; private set; }
    public bool IsLoading => _loading is { IsCompleted: false };
    /// <summary>Wie viele Channels bisher angekommen sind.</summary>
    public int Received { get; private set; }
    /// <summary>Begründung des Servers, wenn er keine Liste herausgibt.</summary>
    public string? Error { get; private set; }

    /// <summary>Läuft schon eine Abfrage, wartet der Aufruf auf diese.</summary>
    public Task LoadAsync(IrcSession session)
    {
        lock (_gate) return IsLoading ? _loading! : _loading = LoadCoreAsync(session);
    }

    private async Task LoadCoreAsync(IrcSession session)
    {
        (Received, Error) = (0, null);
        var list = await session.GetChannelListAsync(count => Received = count);
        var channels = await Task.Run(() => list.Channels.Select(c => c with { Topic = Clean(c.Topic) }).ToList());
        Error = list.Error is not null ? "Der Server gibt keine Liste heraus: " + list.Error
            : !list.Complete ? channels.Count == 0 ? "Der Server antwortet nicht." : "Die Liste kam nicht vollständig an."
            : channels.Count == 0 ? "Die Liste ist leer. Manche Netze geben sie erst eine Weile nach dem Verbinden heraus." : null;
        // Eine alte Liste ist besser als eine halbe.
        if (channels.Count > 0 && (list.Complete || channels.Count >= Channels.Count)) (Channels, LoadedAt) = (channels, DateTime.UtcNow);
    }

    /// <param name="text">Alle Wörter müssen im Namen oder im Thema vorkommen.</param>
    public static List<ListedChannel> Filter(IEnumerable<ListedChannel> channels, string text, int minimumUsers, ChannelOrder order)
    {
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var found = channels.Where(c => c.Users >= minimumUsers && words.All(w =>
            c.Name.Contains(w, StringComparison.OrdinalIgnoreCase) || c.Topic.Contains(w, StringComparison.OrdinalIgnoreCase)));
        // Gleich große Channels stehen immer nach Namen.
        return [.. order switch
        {
            ChannelOrder.MostUsers => found.OrderByDescending(c => c.Users).ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase),
            ChannelOrder.FewestUsers => found.OrderBy(c => c.Users).ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase),
            ChannelOrder.NameAscending => found.OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase),
            _ => found.OrderByDescending(c => c.Name, StringComparer.OrdinalIgnoreCase),
        }];
    }

    internal static string Clean(string topic) => Modes().Replace(PlainText.Strip(topic), "").Trim();

    // InspIRCd und UnrealIRCd stellen die Modi voran: "[+nt] Willkommen".
    [GeneratedRegex(@"^\s*\[\+[^\]]*\]")] private static partial Regex Modes();
}
