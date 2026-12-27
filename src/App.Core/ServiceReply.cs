using System.Globalization;
using System.Text.RegularExpressions;

namespace App.Core;

/// <summary>
/// Antwort von NickServ oder ChanServ auf INFO. Jedes Netz formuliert sie anders und manche auf Deutsch,
/// darum suchen wir nur nach bekannten Zeilen und behalten den ganzen Text.
/// </summary>
public sealed partial record ServiceReply(string Service, IReadOnlyList<string> Lines)
{
    public DateTime? Registered { get; private init; }
    /// <summary>Zuletzt gesehen oder benutzt.</summary>
    public DateTime? LastUsed { get; private init; }
    public string? Founder { get; private init; }
    public string? Description { get; private init; }
    public string? Url { get; private init; }
    public bool NotRegistered { get; private init; }

    public static ServiceReply Parse(string service, IEnumerable<string> raw)
    {
        List<string> lines = [.. raw.Select(l => PlainText.Strip(l).TrimEnd()).Where(l => l.Trim().Length > 0)];
        var reply = new ServiceReply(service, lines) { NotRegistered = lines.Exists(l => Unregistered().IsMatch(l)) };
        foreach (var line in lines)
        {
            if (Field().Match(line) is not { Success: true } field) continue;
            var (key, value) = (field.Groups[1].Value.ToLowerInvariant(), field.Groups[2].Value.Trim());
            reply = key switch
            {
                "founder" or "gründer" or "besitzer" => reply with { Founder = reply.Founder ?? value },
                "description" or "beschreibung" => reply with { Description = reply.Description ?? value },
                "url" or "homepage" or "website" => reply with { Url = reply.Url ?? value },
                _ when key.Contains("regist") => reply with { Registered = reply.Registered ?? ParseDate(value) },
                _ when key.Contains("last seen") || key.Contains("last used") || key.Contains("zuletzt") || key.Contains("letzte") =>
                    reply with { LastUsed = reply.LastUsed ?? ParseDate(value) },
                _ => reply,
            };
        }
        return reply;
    }

    /// <summary>Liest ein Datum in den üblichen Schreibweisen, zum Beispiel "Jul 22 10:04:31 2012 UTC (14 years ago)".</summary>
    internal static DateTime? ParseDate(string text)
    {
        // Der Zusatz in Klammern enthält ebenfalls Zahlen.
        var date = text.Split('(')[0];
        int year, month, day;
        if (Numeric().Match(date) is { Success: true } n)
        {
            var iso = n.Groups["y1"].Success;
            (year, month, day) = (Number(n.Groups[iso ? "y1" : "y2"]), Number(n.Groups[iso ? "m1" : "m2"]), Number(n.Groups[iso ? "d1" : "d2"]));
        }
        else if (Month().Match(date) is { Success: true } name && Year().Match(date) is { Success: true } y && Day().Match(date) is { Success: true } d)
            (year, month, day) = (Number(y), Months[name.Value.ToLowerInvariant()], Number(d));
        else return null;
        if (year is < 1988 or > 2200 || month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(year, month)) return null;

        var time = Time().Match(date) is { Success: true } t && TimeSpan.TryParse(t.Value, CultureInfo.InvariantCulture, out var parsed) ? parsed : TimeSpan.Zero;
        // Unbekannte Zeitzonen wie "CEST" zählen als UTC, für Tag und Jahr ist das genau genug.
        if (Offset().Match(date) is { Success: true } o)
            time -= (o.Value[0] == '-' ? -1 : 1) * new TimeSpan(int.Parse(o.Value[1..3]), int.Parse(o.Value[3..5]), 0);
        return new DateTime(year, month, day, 0, 0, 0, DateTimeKind.Utc) + time;
    }

    private static int Number(Capture text) => int.Parse(text.Value, CultureInfo.InvariantCulture);

    private static readonly Dictionary<string, int> Months = new()
    {
        ["jan"] = 1, ["feb"] = 2, ["mar"] = 3, ["mär"] = 3, ["mrz"] = 3, ["apr"] = 4, ["may"] = 5, ["mai"] = 5, ["jun"] = 6, ["jul"] = 7,
        ["aug"] = 8, ["sep"] = 9, ["oct"] = 10, ["okt"] = 10, ["nov"] = 11, ["dec"] = 12, ["dez"] = 12,
    };

    [GeneratedRegex(@"^\s*([^:]{2,40}?)[\s.]*:\s+(.+)$")] private static partial Regex Field();
    [GeneratedRegex(@"\b(isn't|is not|not) (currently )?registered\b|\bnicht registriert\b", RegexOptions.IgnoreCase)] private static partial Regex Unregistered();
    [GeneratedRegex(@"\b(?<y1>\d{4})-(?<m1>\d\d)-(?<d1>\d\d)|\b(?<d2>\d{1,2})\.(?<m2>\d{1,2})\.(?<y2>\d{4})\b")] private static partial Regex Numeric();
    [GeneratedRegex(@"(?<=\b)(jan|feb|mar|mär|mrz|apr|may|mai|jun|jul|aug|sep|oct|okt|nov|dec|dez)", RegexOptions.IgnoreCase)] private static partial Regex Month();
    [GeneratedRegex(@"(?<![:+\-\d])\d{4}\b(?!:)")] private static partial Regex Year();
    [GeneratedRegex(@"(?<![:+\-\d])\d{1,2}\b(?!:)")] private static partial Regex Day();
    [GeneratedRegex(@"\b\d{1,2}:\d\d(:\d\d)?(?!\d)")] private static partial Regex Time();
    [GeneratedRegex(@"(?<=\s)[+-]\d{4}\b")] private static partial Regex Offset();
}
