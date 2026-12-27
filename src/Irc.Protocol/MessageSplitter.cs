using System.Text;

namespace Irc.Protocol;

public static class MessageSplitter
{
    /// <summary>
    /// Teilt Text so, dass jeder Teil höchstens <paramref name="maxBytes"/> UTF-8-Bytes hat.
    /// Getrennt wird möglichst an Leerzeichen, nie innerhalb eines sichtbaren Zeichens.
    /// </summary>
    public static IEnumerable<string> Split(string text, int maxBytes)
    {
        while (Encoding.UTF8.GetByteCount(text) > maxBytes)
        {
            int bytes = 0, end = 0, lastSpace = 0;
            foreach (var element in Elements(text))
            {
                var size = Encoding.UTF8.GetByteCount(element);
                if (bytes + size > maxBytes) break;
                bytes += size;
                end += element.Length;
                if (element == " ") lastSpace = end;
            }
            if (end == 0) end = char.IsSurrogatePair(text, 0) ? 2 : 1; // einzelnes riesiges Zeichen
            else if (lastSpace > end / 2 && text[end] != ' ') end = lastSpace;
            yield return text[..end].TrimEnd(' ');
            text = text[end..].TrimStart(' ');
        }
        if (text.Length > 0) yield return text;
    }

    private static IEnumerable<string> Elements(string text)
    {
        var elements = System.Globalization.StringInfo.GetTextElementEnumerator(text);
        while (elements.MoveNext()) yield return elements.GetTextElement();
    }
}
