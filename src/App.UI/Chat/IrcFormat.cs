using System.Text;
using System.Text.RegularExpressions;

namespace App.UI.Chat;

[Flags]
public enum TextStyle { None = 0, Bold = 1, Italic = 2, Underline = 4, Strike = 8, Mono = 16 }

public readonly record struct TextSpan(string Text, TextStyle Style = TextStyle.None, int? Color = null, string? Url = null);

/// <summary>Zerlegt IRC-Text mit mIRC-Steuerzeichen und Links in Abschnitte.</summary>
public static partial class IrcFormat
{
    // Hintergrundfarben und Hex-Farben (\x04) werden erkannt und verworfen.
    [GeneratedRegex(@"\G\x03(?:(?<fg>\d{1,2})(?:,\d{1,2})?)?")]
    private static partial Regex ColorCode();

    [GeneratedRegex(@"\G\x04(?:[0-9a-fA-F]{6}(?:,[0-9a-fA-F]{6})?)?")]
    private static partial Regex HexCode();

    [GeneratedRegex(@"https?://[^\s<>""]+", RegexOptions.IgnoreCase)]
    private static partial Regex Link();

    public static List<TextSpan> Parse(string text)
    {
        var spans = new List<TextSpan>();
        var buffer = new StringBuilder();
        var style = TextStyle.None;
        int? color = null;

        void Flush()
        {
            if (buffer.Length == 0) return;
            AddWithLinks(spans, buffer.ToString(), style, color);
            buffer.Clear();
        }

        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c >= ' ' || c == '\t') { buffer.Append(c); continue; }
            Flush();
            switch (c)
            {
                case '\x02': style ^= TextStyle.Bold; break;
                case '\x1D': style ^= TextStyle.Italic; break;
                case '\x1F': style ^= TextStyle.Underline; break;
                case '\x1E': style ^= TextStyle.Strike; break;
                case '\x11': style ^= TextStyle.Mono; break;
                case '\x0F': style = TextStyle.None; color = null; break;
                case '\x03':
                    var match = ColorCode().Match(text, i);
                    color = match.Groups["fg"].Success && int.Parse(match.Groups["fg"].Value) is < 16 and var n ? n : null;
                    i += match.Length - 1;
                    break;
                case '\x04':
                    i += HexCode().Match(text, i).Length - 1;
                    break;
            }
        }
        Flush();
        return spans;
    }

    private static void AddWithLinks(List<TextSpan> spans, string text, TextStyle style, int? color)
    {
        var position = 0;
        foreach (Match match in Link().Matches(text))
        {
            var url = TrimUrl(match.Value);
            if (match.Index > position) spans.Add(new(text[position..match.Index], style, color));
            spans.Add(new(url, style, color, url));
            position = match.Index + url.Length;
        }
        if (position < text.Length) spans.Add(new(text[position..], style, color));
    }

    private static string TrimUrl(string url)
    {
        while (url.Length > 0)
        {
            var last = url[^1];
            var unbalanced = last == ')' && url.Count(c => c == ')') > url.Count(c => c == '(');
            if (!unbalanced && !".,;:!?'".Contains(last)) break;
            url = url[..^1];
        }
        return url;
    }
}
