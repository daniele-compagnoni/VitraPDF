namespace VitraPdf.Qpdf;

/// <summary>
/// Makes deleted pages really go. A page that a bookmark, link or form field still points to stays
/// in the saved file with all its content, so it is erased, and what pointed to it is tidied away.
/// </summary>
internal static class Cleanup
{
    public static void Remove(Qpdf pdf, IReadOnlyList<uint> originals, IReadOnlySet<int> deleted, Destinations destinations)
    {
        bool Gone(Target? target) => target is not null && deleted.Contains(target.Page);

        var root = pdf.Root;
        if (pdf.Has(root, "/Outlines")) Outline(pdf, pdf.Get(root, "/Outlines"), destinations, Gone, [], 0);
        if (pdf.Has(root, "/OpenAction"))
        {
            var open = pdf.Get(root, "/OpenAction");
            if (Gone(pdf.IsDictionary(open) ? destinations.OfAction(open) : destinations.Resolve(open))) pdf.Remove(root, "/OpenAction");
        }

        for (int i = 0; i < pdf.PageCount; i++) Links(pdf, pdf.Page(i), destinations, Gone);
        Fields(pdf, originals, deleted);

        foreach (int index in deleted) pdf.Erase(originals[index]);
    }

    /// <summary>
    /// Drops entries that led only to deleted pages. An entry with others under it that survive stays,
    /// without a destination. Everything else about the outline is left as it was.
    /// </summary>
    /// <returns>How many entries are left directly under the parent.</returns>
    private static int Outline(Qpdf pdf, uint parent, Destinations destinations, Func<Target?, bool> gone, HashSet<int> seen, int depth)
    {
        var kept = new List<uint>();
        var node = parent;
        for (var key = "/First"; depth < 32 && pdf.Has(node, key); key = "/Next")
        {
            node = pdf.Get(node, key);
            if (!pdf.IsDictionary(node) || !seen.Add(pdf.Id(node))) break; // guards against loops
            int under = Outline(pdf, node, destinations, gone, seen, depth + 1);
            if (gone(destinations.Of(node)))
            {
                if (under == 0) continue;
                pdf.Remove(node, "/Dest");
                pdf.Remove(node, "/A");
            }
            kept.Add(node);
        }

        for (int i = 0; i < kept.Count; i++)
        {
            if (i > 0) pdf.Set(kept[i], "/Prev", kept[i - 1]);
            else pdf.Remove(kept[i], "/Prev");
            if (i + 1 < kept.Count) pdf.Set(kept[i], "/Next", kept[i + 1]);
            else pdf.Remove(kept[i], "/Next");
        }
        if (kept.Count > 0)
        {
            pdf.Set(parent, "/First", kept[0]);
            pdf.Set(parent, "/Last", kept[^1]);
            // The sign says whether the entry is open; the size is corrected to what is there.
            bool closed = pdf.Has(parent, "/Count") && pdf.Int(pdf.Get(parent, "/Count")) < 0;
            pdf.Set(parent, "/Count", pdf.NewInt(closed ? -kept.Count : kept.Count));
        }
        else
        {
            pdf.Remove(parent, "/First");
            pdf.Remove(parent, "/Last");
            pdf.Remove(parent, "/Count");
        }
        return kept.Count;
    }

    private static void Links(Qpdf pdf, uint page, Destinations destinations, Func<Target?, bool> gone)
    {
        if (!pdf.Has(page, "/Annots")) return;
        var annotations = pdf.Get(page, "/Annots");
        var left = pdf.NewArray();
        bool removed = false;
        for (int i = 0; i < pdf.Count(annotations); i++)
        {
            var annotation = pdf.Item(annotations, i);
            if (pdf.Has(annotation, "/Subtype") && pdf.Name(pdf.Get(annotation, "/Subtype")) == "/Link" && gone(destinations.Of(annotation)))
                removed = true;
            else
                pdf.Append(left, annotation);
        }
        if (removed) pdf.Set(page, "/Annots", left);
    }

    /// <summary>Takes out form fields whose every box was on a deleted page.</summary>
    private static void Fields(Qpdf pdf, IReadOnlyList<uint> originals, IReadOnlySet<int> deleted)
    {
        if (!pdf.Has(pdf.Root, "/AcroForm")) return;
        var form = pdf.Get(pdf.Root, "/AcroForm");
        if (!pdf.Has(form, "/Fields")) return;

        var doomed = new HashSet<int>();
        foreach (int index in deleted)
        {
            if (!pdf.Has(originals[index], "/Annots")) continue;
            var annotations = pdf.Get(originals[index], "/Annots");
            for (int i = 0; i < pdf.Count(annotations); i++)
                if (pdf.Id(pdf.Item(annotations, i)) is int id and not 0) doomed.Add(id);
        }
        // A box shared with a page that stays is not doomed.
        for (int p = 0; p < pdf.PageCount; p++)
        {
            if (!pdf.Has(pdf.Page(p), "/Annots")) continue;
            var annotations = pdf.Get(pdf.Page(p), "/Annots");
            for (int i = 0; i < pdf.Count(annotations); i++) doomed.Remove(pdf.Id(pdf.Item(annotations, i)));
        }
        if (doomed.Count > 0) pdf.Set(form, "/Fields", Prune(pdf, pdf.Get(form, "/Fields"), doomed, 0));
    }

    private static uint Prune(Qpdf pdf, uint fields, HashSet<int> doomed, int depth)
    {
        var left = pdf.NewArray();
        for (int i = 0; i < pdf.Count(fields); i++)
        {
            var field = pdf.Item(fields, i);
            if (doomed.Contains(pdf.Id(field))) continue;
            if (depth < 32 && pdf.Has(field, "/Kids"))
            {
                var kids = Prune(pdf, pdf.Get(field, "/Kids"), doomed, depth + 1);
                if (pdf.Count(kids) == 0) continue;
                pdf.Set(field, "/Kids", kids);
            }
            pdf.Append(left, field);
        }
        return left;
    }
}
