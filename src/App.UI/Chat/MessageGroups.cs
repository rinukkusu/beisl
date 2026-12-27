using Irc.Storage;

namespace App.UI.Chat;

/// <summary>Fasst aufeinanderfolgende Nachrichten einer Person zusammen.</summary>
public static class MessageGroups
{
    private static readonly TimeSpan Gap = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Soll über der Nachricht stehen, worauf sie antwortet? Dienste wie ChanServ hängen das an jede Zeile einer langen Ausgabe,
    /// und oft ist es ein Befehl, den wir gar nicht im Verlauf haben.
    /// </summary>
    public static bool ShowsReply(ChatMessage? previous, ChatMessage message) =>
        message.ReplyTo is not null
        && (message.Kind != MessageKind.Notice || message.ReplyText is not null)
        && !(IsSameSpeaker(previous, message) && previous!.ReplyTo == message.ReplyTo);

    public static bool StartsGroup(ChatMessage? previous, ChatMessage message) =>
        !IsSameSpeaker(previous, message) || message.IsEvent || message.Time - previous!.Time > Gap || ShowsReply(previous, message);

    private static bool IsSameSpeaker(ChatMessage? previous, ChatMessage message) =>
        previous is not null && previous.Nick == message.Nick && previous.Kind == message.Kind;
}
