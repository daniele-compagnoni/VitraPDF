using System.Text;

namespace VitraPdf.Core;

/// <summary>What a new bookmark is called, from what is on the page where it is put.</summary>
public static class BookmarkNames
{
    /// <summary>The longest a name made from the page's words gets, in characters.</summary>
    public const int Longest = 48;

    /// <summary>
    /// The best name for a bookmark: the section the place is in, else the first words from there,
    /// else the fallback (the page's number, as a name).
    /// </summary>
    /// <param name="outline">The document's own outline, or null when it has none.</param>
    /// <param name="page">The page as it is in the file.</param>
    /// <param name="down">How far down the page, as a fraction.</param>
    /// <param name="text">The characters of the page, or null when they are not known.</param>
    public static string Suggest(IReadOnlyList<OutlineEntry>? outline, int page, double down, PageText? text, string fallback) =>
        (outline is null ? null : Section(outline, page, down)) ?? (text is null ? null : Words(text, down)) ?? fallback;

    /// <returns>The title of the last outline entry at or before the place, or null.</returns>
    public static string? Section(IReadOnlyList<OutlineEntry> outline, int page, double down)
    {
        OutlineEntry? best = null;
        foreach (var entry in outline)
        {
            if (entry.Page < 0 || entry.Title.Trim().Length == 0) continue;
            // A little slack: a bookmark put just above a heading still belongs to it.
            bool before = entry.Page < page || (entry.Page == page && entry.Top <= down + 0.03);
            if (!before) continue;
            if (best is null || entry.Page > best.Page || (entry.Page == best.Page && entry.Top >= best.Top)) best = entry;
        }
        return best is null ? null : Tidy(best.Title);
    }

    /// <returns>The first words from the line at <paramref name="down"/> on, or null when there are none to speak of.</returns>
    public static string? Words(PageText text, double down)
    {
        var words = new StringBuilder();
        bool started = false;
        for (int i = 0; i < text.Count && words.Length < Longest * 2; i++)
        {
            if (!started)
            {
                // The first line that reaches below the top of the view.
                if (text.Boxes[i].IsEmpty || text.Boxes[i].Bottom <= down - 0.002) continue;
                started = true;
            }
            int c = text.Chars[i];
            if (c is < 0 or > 0x10FFFF || (c >= 0xD800 && c <= 0xDFFF)) continue;
            // One line is a name; a line of nothing much (a page number) is read past.
            if (c is 10 or 13 && words.ToString().Count(char.IsLetterOrDigit) >= 3) break;
            words.Append(char.ConvertFromUtf32(c));
        }
        var line = Tidy(words.ToString());
        if (line.Count(char.IsLetterOrDigit) < 3) return null;
        if (line.Length <= Longest) return line;
        // Cut at a word, not in the middle of one.
        int cut = line.LastIndexOf(' ', Longest);
        return line[..(cut > Longest / 2 ? cut : Longest)].TrimEnd(',', ';', ':', '-', '.') + "…";
    }

    private static string Tidy(string text)
    {
        var tidy = new StringBuilder();
        bool space = false;
        foreach (char c in text.Trim())
        {
            if (char.IsWhiteSpace(c) || char.IsControl(c)) space = true;
            else
            {
                if (space && tidy.Length > 0) tidy.Append(' ');
                tidy.Append(c);
                space = false;
            }
        }
        return tidy.ToString();
    }
}
