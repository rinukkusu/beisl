namespace App.UI.Chat;

/// <summary>
/// Welcher Ausschnitt [Start, End) des Verlaufs im DOM liegt. Solange Text markiert ist (pinned),
/// werden keine Zeilen entfernt, sonst ginge die Auswahl verloren.
/// </summary>
public sealed class ChatWindow
{
    public const int Chunk = 150;
    public const int Max = 450;
    public const int PinnedMax = 5000;

    public int Start { get; private set; }
    public int End { get; private set; }
    public int Size => End - Start;

    public void ShowTail(int total)
    {
        End = total;
        Start = Math.Max(0, total - Max);
    }

    public void Show(int start, int end) => (Start, End) = (start, end);

    public void ShowAround(int index, int total)
    {
        Start = Math.Clamp(index - Max / 2, 0, Math.Max(0, total - Max));
        End = Math.Min(total, Start + Max);
    }

    public bool ExtendOlder(bool pinned)
    {
        if (Start == 0 || (pinned && Size >= PinnedMax)) return false;
        Start = Math.Max(0, Start - Chunk);
        if (!pinned) End = Math.Min(End, Start + Max);
        return true;
    }

    public bool ExtendNewer(int total, bool pinned)
    {
        if (End >= total || (pinned && Size >= PinnedMax)) return false;
        End = Math.Min(total, End + Chunk);
        if (!pinned) Start = Math.Max(Start, End - Max);
        return true;
    }

    /// <summary>Zurück auf normale Größe, um die sichtbare Zeile herum.</summary>
    public bool Trim(int visibleIndex)
    {
        if (Size <= Max) return false;
        var (oldStart, oldEnd) = (Start, End);
        Start = Math.Clamp(visibleIndex - Max / 2, oldStart, oldEnd - Max);
        End = Start + Max;
        return true;
    }
}
