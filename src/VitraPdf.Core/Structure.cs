namespace VitraPdf.Core;

/// <summary>A file carried inside a document.</summary>
/// <param name="Source">The file to take it from, or null when the document already has it.</param>
public sealed record Attachment(string Name, string Description, long Size, string? Source = null);

/// <summary>How pages are numbered from <paramref name="Start"/> (a position) until the next range.</summary>
/// <param name="Style">D (1, 2), r (i, ii), R (I, II), a, A, or empty for the prefix alone.</param>
public sealed record LabelRange(int Start, string Style, string Prefix = "", int Number = 1)
{
    public static readonly string[] Styles = ["D", "r", "R", "a", "A", ""];

    /// <returns>The label of a position, or its plain number when no range covers it.</returns>
    public static string Label(IReadOnlyList<LabelRange> ranges, int position)
    {
        var range = ranges.Where(r => r.Start <= position).MaxBy(r => r.Start);
        if (range is null) return $"{position + 1}";
        int number = range.Number + position - range.Start;
        return range.Prefix + range.Style switch
        {
            "D" => $"{number}",
            "r" => Roman(number).ToLowerInvariant(),
            "R" => Roman(number),
            "a" => Letters(number, 'a'),
            "A" => Letters(number, 'A'),
            _ => "",
        };
    }

    /// <summary>The ranges after pages moved: each page keeps its label, and inserted ones carry on.</summary>
    public static IReadOnlyList<LabelRange> Follow(IReadOnlyList<LabelRange> ranges, IReadOnlyList<PageSlot> slots)
    {
        var after = new List<LabelRange>();
        if (ranges.Count == 0) return after;
        LabelRange? previous = null;
        for (int i = 0; i < slots.Count; i++)
        {
            // Written as a range starting here, so that two positions compare by style, prefix and number.
            LabelRange here;
            if (slots[i].Source == 0 && ranges.Where(r => r.Start <= slots[i].Page).MaxBy(r => r.Start) is { } range)
                here = range with { Start = i, Number = range.Number + slots[i].Page - range.Start };
            else here = previous is null ? new LabelRange(i, "D") : previous with { Start = i, Number = previous.Number + 1 };

            if (previous is null || here != previous with { Start = i, Number = previous.Number + 1 }) after.Add(here);
            previous = here;
        }
        return after;
    }

    private static string Roman(int number)
    {
        (int Value, string Text)[] parts = [(1000, "M"), (900, "CM"), (500, "D"), (400, "CD"), (100, "C"), (90, "XC"),
            (50, "L"), (40, "XL"), (10, "X"), (9, "IX"), (5, "V"), (4, "IV"), (1, "I")];
        var text = new System.Text.StringBuilder();
        foreach (var (value, part) in parts)
            for (; number >= value && text.Length < 100; number -= value) text.Append(part);
        return text.ToString();
    }

    /// <summary>A to Z, then AA to ZZ, and so on.</summary>
    private static string Letters(int number, char first) =>
        number < 1 ? "" : new string((char)(first + (number - 1) % 26), Math.Min((number - 1) / 26 + 1, 20));
}

/// <summary>One entry of the outline, listed in reading order with its depth.</summary>
/// <param name="Source">The source its page is in, or -1 when it does not lead to a page.</param>
/// <param name="Original">Its place in the file's outline, so that the rest of it is kept; -1 for a new one.</param>
public sealed record OutlineItem(string Title, int Depth, int Source, int Page, int Original = -1);

/// <summary>Changes to an outline. An entry takes the entries under it wherever it goes.</summary>
public static class OutlineEdit
{
    /// <returns>The position just past the entry and everything under it.</returns>
    public static int End(IReadOnlyList<OutlineItem> items, int at)
    {
        int end = at + 1;
        while (end < items.Count && items[end].Depth > items[at].Depth) end++;
        return end;
    }

    /// <summary>Drops entries whose page is gone, unless entries under them remain.</summary>
    public static IReadOnlyList<OutlineItem> Prune(IReadOnlyList<OutlineItem> items, IReadOnlyList<PageSlot> slots)
    {
        var present = slots.Select(s => (s.Source, s.Page)).ToHashSet();
        var keep = new bool[items.Count];
        int shallowestBelow = int.MaxValue; // depth of the nearest kept entry after this one
        for (int i = items.Count - 1; i >= 0; i--)
        {
            var item = items[i];
            bool gone = item.Source >= 0 && !present.Contains((item.Source, item.Page));
            keep[i] = !gone || (i + 1 < items.Count && shallowestBelow > item.Depth && shallowestBelow != int.MaxValue);
            if (!keep[i]) continue;
            shallowestBelow = item.Depth;
        }
        return keep.All(k => k) ? items : items.Where((_, i) => keep[i]).ToArray();
    }

    public static IReadOnlyList<OutlineItem> Rename(IReadOnlyList<OutlineItem> items, int at, string title) =>
        items.Select((item, i) => i == at ? item with { Title = title } : item).ToArray();

    public static IReadOnlyList<OutlineItem> Delete(IReadOnlyList<OutlineItem> items, int at) =>
        items.Where((_, i) => i < at || i >= End(items, at)).ToArray();

    /// <summary>Adds after an entry and what is under it, at its depth; at the end when there is none.</summary>
    public static IReadOnlyList<OutlineItem> Add(IReadOnlyList<OutlineItem> items, int after, OutlineItem item)
    {
        var all = items.ToList();
        if (after < 0 || after >= items.Count) all.Add(item with { Depth = 0 });
        else all.Insert(End(items, after), item with { Depth = items[after].Depth });
        return all;
    }

    /// <summary>Swaps an entry with the one before or after it under the same parent.</summary>
    public static IReadOnlyList<OutlineItem> Move(IReadOnlyList<OutlineItem> items, int at, int step)
    {
        int first = -1, second = -1;
        if (step > 0)
        {
            int next = End(items, at);
            if (next < items.Count && items[next].Depth == items[at].Depth) (first, second) = (at, next);
        }
        else
        {
            int previous = at - 1;
            while (previous >= 0 && items[previous].Depth > items[at].Depth) previous--;
            if (previous >= 0 && items[previous].Depth == items[at].Depth) (first, second) = (previous, at);
        }
        if (first < 0) return items;
        int end = End(items, second);
        return [.. items.Take(first), .. items.Take(end).Skip(second), .. items.Take(second).Skip(first), .. items.Skip(end)];
    }

    /// <summary>Puts an entry one level deeper (under the one before it) or back out.</summary>
    public static IReadOnlyList<OutlineItem> Nest(IReadOnlyList<OutlineItem> items, int at, int step)
    {
        if (step > 0 && (at == 0 || items[at - 1].Depth < items[at].Depth)) return items; // nothing to go under
        if (step < 0 && items[at].Depth == 0) return items;
        int end = End(items, at);
        return items.Select((item, i) => i >= at && i < end ? item with { Depth = item.Depth + Math.Sign(step) } : item).ToArray();
    }
}
