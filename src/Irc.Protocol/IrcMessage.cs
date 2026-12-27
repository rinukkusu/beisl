using System.Text;

namespace Irc.Protocol;

/// <summary>Absender einer Nachricht: nick!user@host oder ein Servername.</summary>
public readonly record struct IrcSource(string Nick, string? User = null, string? Host = null)
{
    public static IrcSource Parse(string text)
    {
        string? host = null, user = null;
        var at = text.IndexOf('@');
        if (at >= 0) (text, host) = (text[..at], text[(at + 1)..]);
        var bang = text.IndexOf('!');
        if (bang >= 0) (text, user) = (text[..bang], text[(bang + 1)..]);
        return new(text, user, host);
    }

    public override string ToString() => Nick + (User is null ? "" : "!" + User) + (Host is null ? "" : "@" + Host);
}

/// <summary>Eine IRC-Zeile mit IRCv3-Tags.</summary>
public sealed class IrcMessage
{
    private static readonly IReadOnlyDictionary<string, string> NoTags = new Dictionary<string, string>();

    public IrcMessage(string command, params string[] parameters) => (Command, Parameters) = (command, parameters);

    public IReadOnlyDictionary<string, string> Tags { get; init; } = NoTags;
    public IrcSource? Source { get; init; }
    public string Command { get; }
    public IReadOnlyList<string> Parameters { get; }

    /// <summary>Parameter an der Stelle oder leer, falls der Server ihn weglässt.</summary>
    public string this[int index] => index < Parameters.Count ? Parameters[index] : "";

    public string Last => Parameters.Count > 0 ? Parameters[^1] : "";
    public string Nick => Source?.Nick ?? "";
    public string? Tag(string name) => Tags.GetValueOrDefault(name);

    public static bool TryParse(string line, out IrcMessage message)
    {
        message = null!;
        var rest = line.AsSpan().TrimEnd("\r\n");
        var tags = NoTags;
        IrcSource? source = null;

        if (rest.StartsWith("@"))
        {
            tags = ParseTags(NextWord(ref rest)[1..]);
            rest = rest.TrimStart(' ');
        }
        if (rest.StartsWith(":"))
        {
            source = IrcSource.Parse(NextWord(ref rest)[1..].ToString());
            rest = rest.TrimStart(' ');
        }

        var command = NextWord(ref rest).ToString().ToUpperInvariant();
        if (command.Length == 0) return false;

        var parameters = new List<string>();
        while ((rest = rest.TrimStart(' ')).Length > 0)
        {
            if (rest[0] == ':')
            {
                parameters.Add(rest[1..].ToString());
                break;
            }
            parameters.Add(NextWord(ref rest).ToString());
        }
        message = new(command, [.. parameters]) { Tags = tags, Source = source };
        return true;
    }

    /// <summary>Zeile ohne Zeilenende. Steuerzeichen, die eine zweite Zeile erzeugen könnten, sind ein Fehler.</summary>
    public override string ToString()
    {
        var line = new StringBuilder();
        if (Tags.Count > 0)
        {
            line.Append('@');
            line.AppendJoin(';', Tags.Select(t => t.Value.Length == 0 ? t.Key : $"{t.Key}={EscapeTag(t.Value)}"));
            line.Append(' ');
        }
        if (Source is { } source) line.Append(':').Append(source).Append(' ');
        line.Append(Command);
        for (var i = 0; i < Parameters.Count; i++)
        {
            var parameter = Parameters[i];
            var needsColon = parameter.Length == 0 || parameter[0] == ':' || parameter.Contains(' ');
            if (needsColon && i < Parameters.Count - 1)
                throw new FormatException($"Nur der letzte Parameter darf leer sein oder Leerzeichen enthalten: {Command}");
            line.Append(' ');
            if (needsColon) line.Append(':');
            line.Append(parameter);
        }
        var result = line.ToString();
        if (result.AsSpan().ContainsAny('\r', '\n', '\0')) throw new FormatException("Zeilenumbruch in einer IRC-Zeile");
        return result;
    }

    private static ReadOnlySpan<char> NextWord(ref ReadOnlySpan<char> rest)
    {
        var space = rest.IndexOf(' ');
        var word = space < 0 ? rest : rest[..space];
        rest = space < 0 ? [] : rest[(space + 1)..];
        return word;
    }

    public static Dictionary<string, string> ParseTags(ReadOnlySpan<char> text)
    {
        var tags = new Dictionary<string, string>();
        foreach (var range in text.Split(';'))
        {
            var tag = text[range];
            if (tag.Length == 0) continue;
            var equals = tag.IndexOf('=');
            if (equals < 0) tags[tag.ToString()] = "";
            else tags[tag[..equals].ToString()] = UnescapeTag(tag[(equals + 1)..]);
        }
        return tags;
    }

    private static string UnescapeTag(ReadOnlySpan<char> value)
    {
        if (!value.Contains('\\')) return value.ToString();
        var result = new StringBuilder(value.Length);
        for (var i = 0; i < value.Length; i++)
        {
            if (value[i] != '\\') { result.Append(value[i]); continue; }
            if (++i == value.Length) break;
            result.Append(value[i] switch { ':' => ';', 's' => ' ', 'r' => '\r', 'n' => '\n', var c => c });
        }
        return result.ToString();
    }

    private static string EscapeTag(string value) => value
        .Replace("\\", @"\\").Replace(";", @"\:").Replace(" ", @"\s").Replace("\r", @"\r").Replace("\n", @"\n");
}
