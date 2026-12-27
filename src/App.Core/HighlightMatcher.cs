using System.Text.RegularExpressions;

namespace App.Core;

/// <summary>Erkennt, ob eine Nachricht uns meint.</summary>
public sealed class HighlightMatcher
{
    // Zeichen, die in Nicks vorkommen: "max" soll in "maximal" und "max_" nicht anschlagen.
    private const string NickCharacter = @"[\p{L}\p{N}_\[\]\\`^{}|-]";
    private readonly List<Regex> _patterns = [];

    public HighlightMatcher(string nick, IEnumerable<string> words)
    {
        foreach (var word in words.Prepend(nick).Where(w => !string.IsNullOrWhiteSpace(w)))
            if (Compile(word.Trim()) is { } pattern) _patterns.Add(pattern);
    }

    public bool IsMatch(string text) => _patterns.Exists(p => p.IsMatch(text));

    public static bool IsValid(string word) => string.IsNullOrWhiteSpace(word) || Compile(word.Trim()) is not null;

    // NonBacktracking: Kein Ausdruck kann den Client mit einer präparierten Nachricht lahmlegen.
    private static Regex? Compile(string word)
    {
        const RegexOptions options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;
        try
        {
            return word.Length > 2 && word[0] == '/' && word[^1] == '/'
                ? new(word[1..^1], options)
                : new($"(?:^|[^{NickCharacter[1..^1]}]){Regex.Escape(word)}(?:$|[^{NickCharacter[1..^1]}])", options);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException)
        {
            return null;
        }
    }
}
