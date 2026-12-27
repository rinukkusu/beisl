namespace App.UI;

/// <summary>Grobe Zeitspannen auf Deutsch: "vor 3 Jahren", "2 Stunden".</summary>
public static class RelativeTime
{
    public static string Ago(TimeSpan span) => span.TotalMinutes < 1 ? "gerade eben" : "vor " + Text(span, dative: true);

    public static string Span(TimeSpan span) => Text(span, dative: false);

    private static string Text(TimeSpan span, bool dative)
    {
        var (count, one, many) = span.TotalDays switch
        {
            >= 365.25 => (span.TotalDays / 365.25, dative ? "einem Jahr" : "ein Jahr", dative ? "Jahren" : "Jahre"),
            >= 30.5 => (span.TotalDays / 30.5, dative ? "einem Monat" : "ein Monat", dative ? "Monaten" : "Monate"),
            >= 1 => (span.TotalDays, dative ? "einem Tag" : "ein Tag", dative ? "Tagen" : "Tage"),
            >= 1 / 24.0 => (span.TotalHours, dative ? "einer Stunde" : "eine Stunde", "Stunden"),
            _ => (Math.Max(1, span.TotalMinutes), dative ? "einer Minute" : "eine Minute", "Minuten"),
        };
        return (int)count == 1 ? one : $"{(int)count} {many}";
    }
}
