using System.Security.Cryptography;
using VitraPdf.Core;

namespace VitraPdf.Qpdf;

/// <summary>Makes a new document out of pages of others, as for a merge or one part of a split.</summary>
/// <param name="Titles">A name for each input, for the bookmarks. In the order of the job's inserted files.</param>
public sealed record AssembleOptions(OutlineMode Outline, IReadOnlyList<string> Titles);

/// <summary>What a new document needs besides its pages.</summary>
internal static class Assembly
{
    /// <summary>Bookmarks of the inputs, pointed at where their pages went.</summary>
    /// <param name="sources">Source 0 is the new document; the inputs follow.</param>
    public static IReadOnlyList<OutlineItem> Bookmarks(IReadOnlyList<Qpdf> sources, IReadOnlyList<PageSlot> slots, AssembleOptions options)
    {
        var entries = new List<OutlineItem>();
        if (options.Outline == OutlineMode.None) return entries;

        // Inputs in the order their pages first appear.
        foreach (var group in slots.GroupBy(s => s.Source))
        {
            var taken = group.Select(s => s.Page).ToHashSet();
            var outline = Structure.Outline(sources[group.Key]);

            // An entry stays if its page does, or one under it.
            var stays = new bool[outline.Count];
            for (int i = outline.Count - 1; i >= 0; i--)
            {
                stays[i] |= taken.Contains(outline[i].Page);
                if (!stays[i]) continue;
                for (int up = i - 1, depth = outline[i].Depth; up >= 0 && depth > 0; up--)
                    if (outline[up].Depth < depth)
                    {
                        stays[up] = true;
                        depth = outline[up].Depth;
                    }
            }

            int under = 0;
            if (options.Outline == OutlineMode.PerFile)
            {
                entries.Add(new OutlineItem(options.Titles[group.Key - 1], 0, group.Key, group.First().Page));
                under = 1;
            }
            for (int i = 0; i < outline.Count; i++)
                if (stays[i])
                    entries.Add(new OutlineItem(outline[i].Title, outline[i].Depth + under, group.Key,
                        taken.Contains(outline[i].Page) ? outline[i].Page : -1));
        }
        return entries;
    }

    /// <summary>The fonts that typing into the inputs' forms uses, and how they are drawn by default.</summary>
    public static void FormDefaults(Qpdf pdf, IReadOnlyList<Qpdf> sources)
    {
        if (!pdf.Has(pdf.Root, "/AcroForm")) return;
        var form = pdf.Get(pdf.Root, "/AcroForm");
        foreach (var source in sources.Skip(1))
        {
            if (!source.Has(source.Root, "/AcroForm")) continue;
            var theirs = source.Get(source.Root, "/AcroForm");
            if (!pdf.Has(form, "/DA") && source.Has(theirs, "/DA"))
                pdf.Set(form, "/DA", pdf.NewText(source.Utf8(source.Get(theirs, "/DA"))));
            if (!source.Has(theirs, "/DR") || !source.Has(source.Get(theirs, "/DR"), "/Font")) continue;

            var fonts = source.Get(source.Get(theirs, "/DR"), "/Font");
            if (!pdf.Has(form, "/DR")) pdf.Set(form, "/DR", pdf.NewDictionary());
            var resources = pdf.Get(form, "/DR");
            if (!pdf.Has(resources, "/Font")) pdf.Set(resources, "/Font", pdf.NewDictionary());
            var ours = pdf.Get(resources, "/Font");
            foreach (var name in source.Keys(fonts))
            {
                if (pdf.Has(ours, name)) continue;
                var font = source.Get(fonts, name);
                if (!source.IsIndirect(font)) font = source.Indirect(font);
                pdf.Set(ours, name, pdf.CopyFrom(source, font));
            }
        }
    }

    /// <summary>
    /// Restrictions of the inputs stay on the result, so that making a new file is not a way round
    /// them. Without the inputs' own passwords to keep, the result gets one nobody knows.
    /// </summary>
    /// <param name="asked">Protection asked for, or null.</param>
    public static SecurityChange? Carry(SecurityChange? asked, IReadOnlyList<Qpdf> sources)
    {
        bool print = true, copy = true, modify = true, assemble = true, comment = true, forms = true;
        foreach (var source in sources.Skip(1).Where(s => s.IsEncrypted))
        {
            print &= source.AllowsPrint;
            copy &= source.AllowsCopy;
            modify &= source.AllowsModify;
            assemble &= source.AllowsAssembly;
            comment &= source.AllowsComments;
            forms &= source.AllowsForms;
        }
        if (print && copy && modify && assemble && comment && forms) return asked;

        var owner = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24));
        return new SecurityChange(false, asked?.UserPassword ?? "", owner, print, copy, modify, assemble, comment, forms);
    }
}
