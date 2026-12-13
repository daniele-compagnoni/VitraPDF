using System.Text;

namespace VitraPdf.Core;

/// <summary>
/// An area of a page as fractions of its width and height, with the origin at the top left,
/// before any turning by the reader.
/// </summary>
public readonly record struct NormRect(float Left, float Top, float Right, float Bottom)
{
    public bool IsEmpty => Right <= Left || Bottom <= Top;

    public bool Contains(float x, float y) => x >= Left && x <= Right && y >= Top && y <= Bottom;

    /// <summary>Where this area lands on a page turned clockwise by quarter turns.</summary>
    public NormRect Turned(int quarters)
    {
        var (x1, y1) = Turn.ToView(Left, Top, quarters);
        var (x2, y2) = Turn.ToView(Right, Bottom, quarters);
        return new NormRect(Math.Min(x1, x2), Math.Min(y1, y2), Math.Max(x1, x2), Math.Max(y1, y2));
    }
}

/// <summary>Points between a page as the file has it and as it is shown after turning.</summary>
public static class Turn
{
    public static (float X, float Y) ToView(float x, float y, int quarters) => (quarters & 3) switch
    {
        1 => (1 - y, x),
        2 => (1 - x, 1 - y),
        3 => (y, 1 - x),
        _ => (x, y),
    };

    public static (float X, float Y) ToPage(float x, float y, int quarters) => ToView(x, y, 4 - (quarters & 3));
}

/// <summary>The characters of one page with their places. Index i of both arrays is the same character.</summary>
public sealed record PageText(int[] Chars, NormRect[] Boxes)
{
    public static PageText Empty { get; } = new([], []);

    public int Count => Chars.Length;

    /// <returns>The character under the point, else the nearest one, or -1 on a page without text.</returns>
    public int CharAt(float x, float y)
    {
        int best = -1;
        float closest = float.MaxValue;
        for (int i = 0; i < Count; i++)
        {
            var box = Boxes[i];
            if (box.IsEmpty) continue;
            if (box.Contains(x, y)) return i;
            float across = Math.Max(Math.Max(box.Left - x, x - box.Right), 0);
            float down = Math.Max(Math.Max(box.Top - y, y - box.Bottom), 0);
            // A character on the same line wins over a nearer one above or below.
            float distance = across + down * 10;
            if (distance < closest) (best, closest) = (i, distance);
        }
        return best;
    }

    /// <summary>The first and last character of the word around <paramref name="index"/>.</summary>
    public (int First, int Last) WordAt(int index)
    {
        bool Letter(int i) => Rune.IsValid(Chars[i]) && (Rune.IsLetterOrDigit(new Rune(Chars[i])) || Chars[i] is '\'' or '’' or '_');
        if (!Letter(index)) return (index, index);
        int first = index, last = index;
        while (first > 0 && Letter(first - 1)) first--;
        while (last < Count - 1 && Letter(last + 1)) last++;
        return (first, last);
    }

    public string Substring(int first, int last)
    {
        var text = new StringBuilder();
        for (int i = Math.Max(first, 0); i <= Math.Min(last, Count - 1); i++)
            if (Rune.IsValid(Chars[i]) && Chars[i] != 0 && Chars[i] != 0xFFFE) text.Append(new Rune(Chars[i]).ToString());
        return text.ToString();
    }

    /// <summary>One rectangle per run of characters on a line, for highlighting.</summary>
    public IReadOnlyList<NormRect> Lines(int first, int last)
    {
        var lines = new List<NormRect>();
        NormRect? run = null;
        for (int i = Math.Max(first, 0); i <= Math.Min(last, Count - 1); i++)
        {
            var box = Boxes[i];
            if (box.IsEmpty) continue;
            if (run is { } line && SameLine(line, box))
                run = new NormRect(Math.Min(line.Left, box.Left), Math.Min(line.Top, box.Top), Math.Max(line.Right, box.Right), Math.Max(line.Bottom, box.Bottom));
            else
            {
                if (run is { } done) lines.Add(done);
                run = box;
            }
        }
        if (run is { } rest) lines.Add(rest);
        return lines;
    }

    private static bool SameLine(NormRect a, NormRect b)
    {
        float overlap = Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Top, b.Top);
        return overlap > 0.5f * Math.Min(a.Bottom - a.Top, b.Bottom - b.Top);
    }
}

/// <summary>One match of a search.</summary>
public sealed record SearchHit(int Page, int Start, int Length, string Snippet, NormRect[] Areas);

/// <summary>A clickable area: it leads to a page in the document, or to an address.</summary>
/// <param name="Page">The target page, or -1.</param>
/// <param name="Top">How far down the target page to go, as a fraction.</param>
public sealed record PageLink(NormRect Area, int Page, float Top, string? Uri);

/// <summary>One line of a document's outline.</summary>
public sealed record OutlineEntry(string Title, int Depth, int Page, float Top);

/// <summary>A place to return to.</summary>
public readonly record struct Place(int Page, double Down);

/// <summary>Back and forward after jumping around a document.</summary>
public sealed class History
{
    private const int Limit = 100;
    private readonly List<Place> _back = [];
    private readonly Stack<Place> _forward = new();

    public bool CanGoBack => _back.Count > 0;

    public bool CanGoForward => _forward.Count > 0;

    /// <summary>Call before jumping, with where the reader is now.</summary>
    public void Leaving(Place here)
    {
        if (_back.Count == 0 || _back[^1] != here) _back.Add(here);
        if (_back.Count > Limit) _back.RemoveAt(0);
        _forward.Clear();
    }

    public Place? Back(Place here)
    {
        if (_back.Count == 0) return null;
        var target = _back[^1];
        _back.RemoveAt(_back.Count - 1);
        _forward.Push(here);
        return target;
    }

    public Place? Forward(Place here)
    {
        if (_forward.Count == 0) return null;
        _back.Add(here);
        return _forward.Pop();
    }
}
