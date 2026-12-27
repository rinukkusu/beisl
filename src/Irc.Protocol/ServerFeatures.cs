using System.Text;

namespace Irc.Protocol;

/// <summary>Was der Server per ISUPPORT (005) über sich sagt.</summary>
public sealed class ServerFeatures
{
    private readonly Dictionary<string, string> _values = new(StringComparer.OrdinalIgnoreCase);
    private string _listModes = "b", _alwaysParameter = "k", _parameterWhenSet = "l";

    public ServerFeatures() => Names = new(this);

    /// <summary>Vergleicht Nicks und Channels nach den Regeln des Servers.</summary>
    public IrcNameComparer Names { get; }
    public string Network => _values.GetValueOrDefault("NETWORK", "");
    public string ChannelTypes { get; private set; } = "#&";
    /// <summary>Statusmodi, höchster zuerst: "ov".</summary>
    public string PrefixModes { get; private set; } = "ov";
    /// <summary>Zugehörige Zeichen: "@+".</summary>
    public string PrefixSymbols { get; private set; } = "@+";
    public int HistoryLimit => Number("CHATHISTORY", Number("draft/CHATHISTORY", 0));
    public string? BouncerNetworkId => _values.GetValueOrDefault("BOUNCER_NETID");
    internal bool AsciiOnly { get; private set; }

    public bool IsChannel(string name) => name.Length > 0 && ChannelTypes.Contains(name[0]);

    /// <summary>Entfernt den Status-Vorsatz bei Nachrichten nur an Ops, z. B. "@#channel".</summary>
    public string StripStatus(string target) =>
        target.Length > 1 && PrefixSymbols.Contains(target[0]) && IsChannel(target[1..]) ? target[1..] : target;

    public void Apply(IrcMessage message)
    {
        // Erster Parameter ist der eigene Nick, letzter der Hinweistext.
        foreach (var token in message.Parameters.Skip(1).Take(message.Parameters.Count - 2))
        {
            if (token.StartsWith('-')) { _values.Remove(token[1..]); continue; }
            var parts = token.Split('=', 2);
            var value = parts.Length > 1 ? Unescape(parts[1]) : "";
            _values[parts[0]] = value;
            switch (parts[0].ToUpperInvariant())
            {
                case "CASEMAPPING": AsciiOnly = value.Equals("ascii", StringComparison.OrdinalIgnoreCase); break;
                case "CHANTYPES": ChannelTypes = value; break;
                case "PREFIX":
                    var close = value.IndexOf(')');
                    if (close > 0 && value.Length == close * 2)
                        (PrefixModes, PrefixSymbols) = (value[1..close], value[(close + 1)..]);
                    else if (value.Length == 0) (PrefixModes, PrefixSymbols) = ("", "");
                    break;
                case "CHANMODES":
                    var groups = value.Split(',');
                    if (groups.Length >= 3) (_listModes, _alwaysParameter, _parameterWhenSet) = (groups[0], groups[1], groups[2]);
                    break;
            }
        }
    }

    /// <summary>Zerlegt eine MODE-Änderung in einzelne Modi mit Parameter.</summary>
    public IEnumerable<(bool Added, char Mode, string? Parameter)> ParseModes(IReadOnlyList<string> parameters)
    {
        if (parameters.Count == 0) yield break;
        var next = 1;
        var added = true;
        foreach (var c in parameters[0])
        {
            if (c is '+' or '-') { added = c == '+'; continue; }
            var takesParameter = PrefixModes.Contains(c) || _listModes.Contains(c) || _alwaysParameter.Contains(c)
                || (added && _parameterWhenSet.Contains(c));
            yield return (added, c, takesParameter && next < parameters.Count ? parameters[next++] : null);
        }
    }

    private int Number(string key, int fallback) => int.TryParse(_values.GetValueOrDefault(key), out var n) ? n : fallback;

    private static string Unescape(string value)
    {
        if (!value.Contains(@"\x")) return value;
        var result = new StringBuilder();
        for (var i = 0; i < value.Length; i++)
        {
            if (value[i] == '\\' && i + 3 < value.Length && value[i + 1] == 'x'
                && byte.TryParse(value.AsSpan(i + 2, 2), System.Globalization.NumberStyles.HexNumber, null, out var code))
            {
                result.Append((char)code);
                i += 3;
            }
            else result.Append(value[i]);
        }
        return result.ToString();
    }
}

public sealed class IrcNameComparer(ServerFeatures features) : IEqualityComparer<string>
{
    public string Fold(string name) => string.Create(name.Length, (name, features.AsciiOnly), static (span, state) =>
    {
        for (var i = 0; i < span.Length; i++)
        {
            var c = state.name[i];
            span[i] = c switch
            {
                >= 'A' and <= 'Z' => (char)(c + 32),
                '[' when !state.AsciiOnly => '{',
                ']' when !state.AsciiOnly => '}',
                '\\' when !state.AsciiOnly => '|',
                '~' when !state.AsciiOnly => '^',
                _ => c,
            };
        }
    });

    public bool Equals(string? x, string? y) => x is null || y is null ? x == y : Fold(x) == Fold(y);
    public int GetHashCode(string name) => Fold(name).GetHashCode();
}
