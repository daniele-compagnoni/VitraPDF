using VitraPdf.Core;

namespace VitraPdf.Qpdf;

/// <summary>A file pages are inserted from.</summary>
public sealed record SourceFile(string Path, string? Password = null);

/// <summary>Write <paramref name="Pages"/> of a document to <paramref name="Output"/>.</summary>
/// <param name="Source">Source 0 of the pages.</param>
/// <param name="Inserted">Sources 1 and up.</param>
/// <param name="AllowDamaged">Write even though qpdf had to repair the source. Never to replace the original.</param>
public sealed record EditJob(string Source, string? Password, IReadOnlyList<SourceFile> Inserted, IReadOnlyList<PageSlot> Pages,
    string Output, bool AllowDamaged = false, DocumentProperties? Properties = null, SecurityChange? Security = null,
    IReadOnlyList<OutlineItem>? Outline = null, IReadOnlyList<Attachment>? Attachments = null, IReadOnlyList<LabelRange>? Labels = null);

public enum EditStatus
{
    Ok,
    NeedsPassword,
    /// <summary>A source is damaged, so what was read of it may be incomplete.</summary>
    Damaged,
    Failed,
}

/// <summary>
/// Changes the pages of a document and writes the result as a new file. The document itself is edited,
/// rather than pages being collected into an empty one, so that everything belonging to the document
/// as a whole (metadata, tags, labels, attachments, named destinations, restrictions) stays.
/// </summary>
public static class PageEditor
{
    public static EditStatus Write(EditJob job)
    {
        var sources = new List<Qpdf>(); // must all stay open until the output is written
        try
        {
            var pdf = Qpdf.Open(job.Source, job.Password);
            sources.Add(pdf);
            foreach (var file in job.Inserted) sources.Add(Qpdf.Open(file.Path, file.Password));
            foreach (var source in sources) source.PushInheritedAttributes();

            // The outline is gathered first: deleting pages tidies the one in the file.
            var entries = job.Outline is null ? [] : Structure.Nodes(pdf);
            var targets = job.Outline is null ? [] : Structure.Outline(pdf).Select(item => item.Page).ToArray();

            Apply(pdf, sources, job.Pages);
            if (job.Outline is not null)
                Structure.WriteOutline(pdf, OutlineEdit.Prune(job.Outline, job.Pages), entries, targets, job.Pages);
            if (job.Attachments is not null) Structure.WriteAttachments(pdf, job.Attachments);
            if (job.Labels is not null) Structure.WriteLabels(pdf, job.Labels);
            if (job.Properties is not null) Properties.Write(pdf, job.Properties);

            bool damaged = false;
            foreach (var source in sources) damaged |= source.HadWarnings();
            if (damaged && !job.AllowDamaged) return EditStatus.Damaged;

            pdf.Save(job.Output, job.Security);
            return ReadsBack(job) ? EditStatus.Ok : EditStatus.Failed;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return EditStatus.Failed; // a file to attach has gone, or the disk is full
        }
        catch (QpdfException error)
        {
            return error.NeedsPassword ? EditStatus.NeedsPassword : EditStatus.Failed;
        }
        finally
        {
            sources.ForEach(s => s.Dispose());
        }
    }

    /// <summary>Opens what was written and counts its pages, before anyone trusts it.</summary>
    private static bool ReadsBack(EditJob job)
    {
                var password = job.Security switch
        {
            null => job.Password,
            { Remove: true } => null,
            _ => job.Security.OwnerPassword,
        };
        using var written = Qpdf.Open(job.Output, password);
        return written.PageCount == job.Pages.Count;
    }

    private static void Apply(Qpdf pdf, IReadOnlyList<Qpdf> sources, IReadOnlyList<PageSlot> slots)
    {
        var originals = Enumerable.Range(0, pdf.PageCount).Select(pdf.Page).ToArray();
        var destinations = new Destinations(pdf); // while the pages are still where they were
        var labels = PageLabels.Read(pdf);

        var kept = slots.Where(s => s.Source == 0).Select(s => s.Page).ToHashSet();
        var deleted = Enumerable.Range(0, originals.Length).Where(i => !kept.Contains(i)).ToHashSet();
        var others = sources.Select((s, i) => i == 0 ? null : new Destinations(s)).ToArray();

        bool moved = slots.Count != originals.Length || slots.Where((s, i) => s.Source != 0 || s.Page != i).Any();
        if (moved)
        {
            foreach (var page in originals) pdf.RemovePage(page);
            var seen = new HashSet<(int, int)>();
            foreach (var slot in slots)
            {
                bool again = !seen.Add((slot.Source, slot.Page));
                var page = slot.Source == 0 ? originals[slot.Page] : sources[slot.Source].Page(slot.Page);
                pdf.AddPage(sources[slot.Source], page);
                if (again) OwnAnnotations(pdf, pdf.Page(pdf.PageCount - 1));
            }
        }

        for (int i = 0; i < slots.Count; i++)
        {
            if (slots[i].Turn == 0) continue;
            var page = pdf.Page(i);
            long now = pdf.Has(page, "/Rotate") ? pdf.Int(pdf.Get(page, "/Rotate")) : 0;
            pdf.Set(page, "/Rotate", pdf.NewInt(((now + slots[i].Turn * 90) % 360 + 360) % 360));
        }

        for (int source = 1; source < sources.Count; source++)
        {
            var positions = new Dictionary<int, int>(); // page of that file -> page of the result
            for (int i = slots.Count - 1; i >= 0; i--)
                if (slots[i].Source == source) positions[slots[i].Page] = i;
            foreach (var (from, to) in positions)
            {
                Relink(sources[source], sources[source].Page(from), pdf, pdf.Page(to), others[source]!, positions);
                AdoptFields(pdf, pdf.Page(to));
            }
        }

        if (deleted.Count > 0) Cleanup.Remove(pdf, originals, deleted, destinations);
        if (moved && labels is not null) PageLabels.Write(pdf, labels, slots);
    }

    /// <summary>
    /// A copied page shares its comments with the page it was copied from. Give it its own.
    /// Form boxes are left off the copy: a field cannot gain a second box this simply.
    /// </summary>
    private static void OwnAnnotations(Qpdf pdf, uint page)
    {
        if (!pdf.Has(page, "/Annots")) return;
        var annotations = pdf.Get(page, "/Annots");
        var own = pdf.NewArray();
        for (int i = 0; i < pdf.Count(annotations); i++)
        {
            var annotation = pdf.Item(annotations, i);
            if (pdf.Has(annotation, "/Subtype") && pdf.Name(pdf.Get(annotation, "/Subtype")) == "/Widget") continue;
            var copy = pdf.Copy(annotation);
            if (pdf.Has(copy, "/P")) pdf.Set(copy, "/P", page);
            pdf.Append(own, pdf.Indirect(copy));
        }
        pdf.Set(page, "/Annots", own);
    }

    /// <summary>Points the links of an inserted page at the inserted copies of their targets.</summary>
    private static void Relink(Qpdf source, uint sourcePage, Qpdf pdf, uint page, Destinations destinations, Dictionary<int, int> positions)
    {
        if (!source.Has(sourcePage, "/Annots") || !pdf.Has(page, "/Annots")) return;
        var originals = source.Get(sourcePage, "/Annots");
        var copies = pdf.Get(page, "/Annots");
        for (int i = 0; i < Math.Min(source.Count(originals), pdf.Count(copies)); i++)
        {
            var original = source.Item(originals, i);
            if (!source.Has(original, "/Subtype") || source.Name(source.Get(original, "/Subtype")) != "/Link") continue;
            if (destinations.Of(original) is not { } target) continue; // a web link or other action: leave as copied
            var copy = pdf.Item(copies, i);
            pdf.Remove(copy, "/A");
            pdf.Remove(copy, "/Dest");
            if (!positions.TryGetValue(target.Page, out int to)) continue;

            var destination = pdf.NewArray();
            pdf.Append(destination, pdf.Page(to));
            foreach (var part in target.View) pdf.Append(destination, pdf.Parse(part));
            pdf.Set(copy, "/Dest", destination);
        }
    }

    /// <summary>Copying a page brings its form fields' boxes but does not register the fields. Do that.</summary>
    private static void AdoptFields(Qpdf pdf, uint page)
    {
        if (!pdf.Has(page, "/Annots")) return;
        var annotations = pdf.Get(page, "/Annots");
        for (int i = 0; i < pdf.Count(annotations); i++)
        {
            var field = pdf.Item(annotations, i);
            if (!pdf.Has(field, "/Subtype") || pdf.Name(pdf.Get(field, "/Subtype")) != "/Widget") continue;
            for (int depth = 0; depth < 32 && pdf.Has(field, "/Parent"); depth++) field = pdf.Get(field, "/Parent");

            if (!pdf.Has(pdf.Root, "/AcroForm"))
            {
                var made = pdf.NewDictionary();
                pdf.Set(made, "/Fields", pdf.NewArray());
                pdf.Set(made, "/NeedAppearances", pdf.Parse("true"));
                pdf.Set(pdf.Root, "/AcroForm", pdf.Indirect(made));
            }
            var form = pdf.Get(pdf.Root, "/AcroForm");
            if (!pdf.Has(form, "/Fields")) pdf.Set(form, "/Fields", pdf.NewArray());
            var fields = pdf.Get(form, "/Fields");
            if (!Enumerable.Range(0, pdf.Count(fields)).Any(n => pdf.Id(pdf.Item(fields, n)) == pdf.Id(field)))
                pdf.Append(fields, field);
        }
    }
}
