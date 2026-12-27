using System.Text.RegularExpressions;

namespace App.Core;

public static partial class PlainText
{
    [GeneratedRegex(@"\x03(?:\d{1,2}(?:,\d{1,2})?)?|\x04(?:[0-9a-fA-F]{6}(?:,[0-9a-fA-F]{6})?)?|[\x00-\x08\x0A-\x1F]")]
    private static partial Regex Codes();

    /// <summary>Text ohne mIRC-Formatierung und Steuerzeichen.</summary>
    public static string Strip(string text) => Codes().Replace(text, "");
}
