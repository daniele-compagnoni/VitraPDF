using System.Globalization;

namespace VitraPdf.Core;

/// <summary>Which pages a typed range stands for, such as "1-3, 7, 12-end" or "odd, reverse".</summary>
public static class PageRange
{
    /// <summary>Terms are separated by commas. Nothing typed means every page.</summary>
    /// <param name="pages">The pages, counted from 0, in the order asked for.</param>
    /// <param name="wrong">The term that could not be understood.</param>
    public static bool TryParse(string text, int count, out IReadOnlyList<int> pages, out string wrong)
    {
        var found = new List<int>();
        bool reverse = false;
        wrong = "";
        pages = [];
        foreach (var term in text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            switch (term.ToLowerInvariant())
            {
                case "reverse": reverse = true; continue;
                case "all": found.AddRange(Enumerable.Range(0, count)); continue;
                case "odd": found.AddRange(Enumerable.Range(0, count).Where(i => i % 2 == 0)); continue;
                case "even": found.AddRange(Enumerable.Range(0, count).Where(i => i % 2 == 1)); continue;
            }
            var ends = term.Split('-', StringSplitOptions.TrimEntries);
            if (ends.Length > 2 || Number(ends[0], count) is not { } from || Number(ends[^1], count) is not { } to)
            {
                wrong = term;
                return false;
            }
            int step = from <= to ? 1 : -1; // 7-3 counts down
            for (int i = from; i != to + step; i += step) found.Add(i - 1);
        }
        if (found.Count == 0) found.AddRange(Enumerable.Range(0, count));
        if (reverse) found.Reverse();
        pages = found;
        return true;
    }

    private static int? Number(string text, int count)
    {
        if (string.Equals(text, "end", StringComparison.OrdinalIgnoreCase)) return count > 0 ? count : null;
        return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int n) && n >= 1 && n <= count ? n : null;
    }
}

/// <summary>Which pages go into which new files.</summary>
public static class Plan
{
    /// <summary>
    /// The pages of a merged document. Input <c>k</c> is source <c>k + 1</c>: source 0 is the new,
    /// empty document. Interleaving takes a page from each input in turn, as for fronts and backs
    /// scanned apart; an input that runs out is passed over.
    /// </summary>
    public static IReadOnlyList<PageSlot> Merge(IReadOnlyList<(IReadOnlyList<int> Pages, int Turn)> inputs, bool interleave)
    {
        var slots = new List<PageSlot>();
        if (!interleave)
            for (int k = 0; k < inputs.Count; k++)
                slots.AddRange(inputs[k].Pages.Select(p => new PageSlot(k + 1, p, inputs[k].Turn)));
        else
            for (int i = 0; i < (inputs.Count == 0 ? 0 : inputs.Max(n => n.Pages.Count)); i++)
                for (int k = 0; k < inputs.Count; k++)
                    if (i < inputs[k].Pages.Count) slots.Add(new PageSlot(k + 1, inputs[k].Pages[i], inputs[k].Turn));
        return slots;
    }

    public static IReadOnlyList<IReadOnlyList<int>> Every(int count, int size) =>
        Enumerable.Range(0, count).Chunk(Math.Max(size, 1)).Select(c => (IReadOnlyList<int>)c).ToArray();

    public static IReadOnlyList<IReadOnlyList<int>> OddAndEven(int count) =>
        new[] { 0, 1 }.Select(half => (IReadOnlyList<int>)Enumerable.Range(0, count).Where(i => i % 2 == half).ToArray())
            .Where(p => p.Count > 0).ToArray();

    /// <summary>
    /// A file for each term, as in "1-3, 4-end". Semicolons instead let one file take several terms,
    /// as in "1, 3; 2, 4".
    /// </summary>
    public static bool TryRanges(string text, int count, out IReadOnlyList<IReadOnlyList<int>> parts, out string wrong)
    {
        var found = new List<IReadOnlyList<int>>();
        parts = found;
        wrong = "";
        var pieces = text.Split(text.Contains(';') ? ';' : ',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        foreach (var piece in pieces)
        {
            if (!PageRange.TryParse(piece, count, out var pages, out wrong)) return false;
            found.Add(pages);
        }
        return found.Count > 0;
    }

    /// <summary>A file from each top-level bookmark to the next. Pages before the first make their own.</summary>
    public static IReadOnlyList<(string Title, IReadOnlyList<int> Pages)> AtBookmarks(IReadOnlyList<OutlineItem> outline, int count)
    {
        var starts = outline.Where(o => o.Depth == 0 && o.Page >= 0 && o.Page < count)
            .GroupBy(o => o.Page).OrderBy(g => g.Key).Select(g => (Page: g.Key, g.First().Title)).ToList();
        if (starts.Count == 0) return [];
        if (starts[0].Page > 0) starts.Insert(0, (0, ""));
        return starts.Select((s, i) => (s.Title,
            (IReadOnlyList<int>)Enumerable.Range(s.Page, (i + 1 < starts.Count ? starts[i + 1].Page : count) - s.Page).ToArray())).ToArray();
    }

    /// <summary>
    /// Runs of pages whose file is no larger than a limit, found by writing and measuring. A single
    /// page larger than the limit still gets its own file.
    /// </summary>
    /// <param name="measure">The size of the file that pages <c>first</c> to <c>first + length - 1</c> make.</param>
    public static async Task<IReadOnlyList<IReadOnlyList<int>>> BySizeAsync(int count, long limit,
        Func<int, int, Task<long>> measure)
    {
        var parts = new List<IReadOnlyList<int>>();
        int guess = 8;
        for (int first = 0; first < count;)
        {
            int left = count - first;
            int fits = 1, over = left + 1; // one page is taken whatever its size
            int ask = Math.Clamp(guess, 1, left);
            while (over - fits > 1)
            {
                if (ask > 1 && await measure(first, ask) <= limit) fits = ask;
                else if (ask > 1) over = ask;
                // Double until it is too much, then halve the gap.
                ask = over > left ? Math.Min(Math.Max(fits * 2, 2), left) : (fits + over) / 2;
                if (ask == fits) break;
            }
            parts.Add(Enumerable.Range(first, fits).ToArray());
            first += fits;
            guess = fits;
        }
        return parts;
    }
}

/// <summary>Names for new files, from a pattern.</summary>
public static class OutputName
{
    /// <summary>
    /// <c>{first}</c> is the first input's name, <c>{date}</c> today, <c>{count}</c> how many inputs,
    /// <c>{part}</c> the number of a split's part, <c>{title}</c> the bookmark a part starts at.
    /// </summary>
    /// <returns>A file name without extension that Windows will take.</returns>
    public static string Make(string pattern, string first, DateOnly date, int count = 1, int part = 0, string title = "")
    {
        var name = pattern
            .Replace("{first}", first, StringComparison.OrdinalIgnoreCase)
            .Replace("{date}", date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase)
            .Replace("{count}", count.ToString(CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase)
            .Replace("{part}", part.ToString(CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase)
            .Replace("{title}", title, StringComparison.OrdinalIgnoreCase);
        return Clean(name, first);
    }

    private static string Clean(string name, string otherwise)
    {
        var clean = new string(name.Select(c => c < ' ' || "<>:\"/\\|?*".Contains(c) ? '-' : c).ToArray()).Trim().TrimEnd('.');
        if (clean.Length > 120) clean = clean[..120].TrimEnd(' ', '.');
        if (clean.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)) clean = clean[..^4].TrimEnd(' ', '.');
        var stem = clean.Split('.')[0].ToUpperInvariant();
        bool reserved = stem is "CON" or "PRN" or "AUX" or "NUL"
            || (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)) && char.IsAsciiDigit(stem[3]));
        if (reserved) clean = "_" + clean;
        if (clean.Length > 0) return clean;
        return otherwise.Length > 0 && otherwise != name ? Clean(otherwise, "") : "Document";
    }

    /// <summary>The path in a folder, with a number added if the name is taken.</summary>
    public static string Free(string folder, string name, Func<string, bool> taken)
    {
        var path = Path.Combine(folder, name + ".pdf");
        for (int n = 2; taken(path); n++) path = Path.Combine(folder, $"{name} ({n}).pdf");
        return path;
    }
}
