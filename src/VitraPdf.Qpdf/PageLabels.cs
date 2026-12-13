using VitraPdf.Core;

namespace VitraPdf.Qpdf;

/// <summary>
/// The page numbers a document shows (i, ii, 1, 2, A-1). They are stored by position, so moving
/// pages means working out each page's label first and writing them again for the new order.
/// </summary>
internal static class PageLabels
{
    /// <param name="Style">/D, /r, /R, /a, /A, or empty for a prefix alone.</param>
    internal sealed record Label(string Style, string Prefix, long Number);

    /// <returns>A label for each page, or null when the document has none.</returns>
    public static Label[]? Read(Qpdf pdf)
    {
        if (!pdf.Has(pdf.Root, "/PageLabels")) return null;
        var ranges = new SortedDictionary<long, uint>();
        Collect(pdf, pdf.Get(pdf.Root, "/PageLabels"), ranges, 0);

        var labels = new Label[pdf.PageCount];
        Label current = new("/D", "", 1);
        long since = 0;
        for (int page = 0; page < labels.Length; page++)
        {
            if (ranges.TryGetValue(page, out var range))
            {
                current = new(
                    pdf.Has(range, "/S") ? pdf.Name(pdf.Get(range, "/S")) : "",
                    pdf.Has(range, "/P") ? pdf.Utf8(pdf.Get(range, "/P")) : "",
                    pdf.Has(range, "/St") ? pdf.Int(pdf.Get(range, "/St")) : 1);
                since = page;
            }
            labels[page] = current with { Number = current.Number + page - since };
        }
        return labels;
    }

    private static void Collect(Qpdf pdf, uint node, SortedDictionary<long, uint> ranges, int depth)
    {
        if (depth > 32) return;
        if (pdf.Has(node, "/Nums"))
        {
            var pairs = pdf.Get(node, "/Nums");
            for (int i = 0; i + 1 < pdf.Count(pairs); i += 2) ranges[pdf.Int(pdf.Item(pairs, i))] = pdf.Item(pairs, i + 1);
        }
        if (pdf.Has(node, "/Kids"))
        {
            var kids = pdf.Get(node, "/Kids");
            for (int i = 0; i < pdf.Count(kids); i++) Collect(pdf, pdf.Item(kids, i), ranges, depth + 1);
        }
    }

    /// <summary>An original page keeps its label; an inserted one carries on from the page before.</summary>
    public static void Write(Qpdf pdf, Label[] originals, IReadOnlyList<PageSlot> slots)
    {
        var numbers = pdf.NewArray();
        Label? previous = null;
        for (int i = 0; i < slots.Count; i++)
        {
            var label = slots[i].Source == 0 ? originals[slots[i].Page]
                : previous is null ? new Label("/D", "", 1)
                : previous with { Number = previous.Number + 1 };
            bool follows = previous is not null && label == previous with { Number = previous.Number + 1 };
            previous = label;
            if (follows) continue;

            var range = pdf.NewDictionary();
            if (label.Style.Length > 0) pdf.Set(range, "/S", pdf.NewName(label.Style));
            if (label.Prefix.Length > 0) pdf.Set(range, "/P", pdf.NewText(label.Prefix));
            if (label.Number != 1) pdf.Set(range, "/St", pdf.NewInt(label.Number));
            pdf.Append(numbers, pdf.NewInt(i));
            pdf.Append(numbers, range);
        }
        var tree = pdf.NewDictionary();
        pdf.Set(tree, "/Nums", numbers);
        pdf.Set(pdf.Root, "/PageLabels", tree);
    }
}
