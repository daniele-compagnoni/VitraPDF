using VitraPdf.Core;

namespace VitraPdf.Qpdf;

/// <summary>Outline, attachments and page labels: reading them, and writing edited ones.</summary>
internal static class Structure
{
    private const int Depth = 32, Most = 20_000;

    // ---- outline ----

    /// <summary>The outline's dictionaries in reading order, with their depths.</summary>
    public static List<(uint Node, int Level)> Nodes(Qpdf pdf)
    {
        var nodes = new List<(uint, int)>();
        var seen = new HashSet<int>();

        void Walk(uint parent, int level)
        {
            var node = parent;
            for (var key = "/First"; pdf.Has(node, key) && nodes.Count < Most; key = "/Next")
            {
                node = pdf.Get(node, key);
                if (!pdf.IsDictionary(node) || !seen.Add(pdf.Id(node))) break; // guards against loops
                nodes.Add((node, level));
                if (level < Depth) Walk(node, level + 1);
            }
        }

        if (pdf.Has(pdf.Root, "/Outlines")) Walk(pdf.Get(pdf.Root, "/Outlines"), 0);
        return nodes;
    }

    public static IReadOnlyList<OutlineItem> Outline(Qpdf pdf)
    {
        var destinations = new Destinations(pdf);
        return Nodes(pdf).Select((n, i) =>
        {
            var target = destinations.Of(n.Node);
            var title = pdf.Has(n.Node, "/Title") ? pdf.Utf8(pdf.Get(n.Node, "/Title")) : "";
            return new OutlineItem(title, n.Level, target is null ? -1 : 0, target?.Page ?? -1, i);
        }).ToArray();
    }

    /// <param name="originals">The file's entries, gathered before any page was moved.</param>
    /// <param name="targets">Where each of those led, as a page of the file, or -1.</param>
    public static void WriteOutline(Qpdf pdf, IReadOnlyList<OutlineItem> items, IReadOnlyList<(uint Node, int Level)> originals,
        IReadOnlyList<int> targets, IReadOnlyList<PageSlot> slots)
    {
        if (items.Count == 0)
        {
            pdf.Remove(pdf.Root, "/Outlines");
            return;
        }
        uint top;
        if (pdf.Has(pdf.Root, "/Outlines") && pdf.Id(pdf.Get(pdf.Root, "/Outlines")) != 0) top = pdf.Get(pdf.Root, "/Outlines");
        else
        {
            top = pdf.Indirect(pdf.NewDictionary());
            pdf.Set(top, "/Type", pdf.NewName("/Outlines"));
            pdf.Set(pdf.Root, "/Outlines", top);
        }

        var positions = new Dictionary<(int, int), int>();
        for (int i = slots.Count - 1; i >= 0; i--) positions[(slots[i].Source, slots[i].Page)] = i;

        var nodes = new uint[items.Count];
        var closed = new bool[items.Count];
        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];
            bool kept = item.Original >= 0 && item.Original < originals.Count;
            var node = nodes[i] = kept ? originals[item.Original].Node : pdf.Indirect(pdf.NewDictionary());
            closed[i] = kept && pdf.Has(node, "/Count") && pdf.Int(pdf.Get(node, "/Count")) < 0;
            pdf.Set(node, "/Title", pdf.NewText(item.Title));
            foreach (var key in new[] { "/First", "/Last", "/Prev", "/Next", "/Count" }) pdf.Remove(node, key);

            if (item.Source < 0) continue; // whatever it did (open a web page, say) it still does
            // An entry that still leads to its own page keeps its exact view of it.
            if (kept && item.Source == 0 && targets[item.Original] == item.Page && positions.ContainsKey((0, item.Page))
                && (pdf.Has(node, "/Dest") || pdf.Has(node, "/A"))) continue;
            pdf.Remove(node, "/Dest");
            pdf.Remove(node, "/A");
            if (!positions.TryGetValue((item.Source, item.Page), out int at)) continue;
            var destination = pdf.NewArray();
            pdf.Append(destination, pdf.Page(at));
            foreach (var part in new[] { "/XYZ", "null", "null", "null" }) pdf.Append(destination, pdf.Parse(part));
            pdf.Set(node, "/Dest", destination);
        }

        int next = 0;
        Link(top, 0);
        pdf.Set(top, "/Count", pdf.NewInt(Showing(0, 0)));

        // Entries at a level, from where the walk has got to, become the parent's children.
        void Link(uint parent, int level)
        {
            var children = new List<uint>();
            while (next < items.Count && items[next].Depth >= level)
            {
                int i = next++;
                pdf.Set(nodes[i], "/Parent", parent);
                children.Add(nodes[i]);
                Link(nodes[i], level + 1);
                int below = Showing(i + 1, level + 1);
                if (below > 0) pdf.Set(nodes[i], "/Count", pdf.NewInt(closed[i] ? -below : below));
            }
            for (int i = 0; i < children.Count; i++)
            {
                if (i > 0) pdf.Set(children[i], "/Prev", children[i - 1]);
                if (i + 1 < children.Count) pdf.Set(children[i], "/Next", children[i + 1]);
            }
            if (children.Count > 0)
            {
                pdf.Set(parent, "/First", children[0]);
                pdf.Set(parent, "/Last", children[^1]);
            }
            else
            {
                pdf.Remove(parent, "/First");
                pdf.Remove(parent, "/Last");
            }
        }

        // How many entries are visible from a position down to the next one above the level.
        int Showing(int from, int level)
        {
            int count = 0, hiddenBelow = int.MaxValue;
            for (int i = from; i < items.Count && items[i].Depth >= level; i++)
            {
                if (items[i].Depth > hiddenBelow) continue;
                count++;
                hiddenBelow = closed[i] ? items[i].Depth : int.MaxValue;
            }
            return count;
        }
    }

    // ---- attachments ----

    private static void Tree(Qpdf pdf, uint node, List<(string Name, uint Spec)> found, int depth)
    {
        if (depth > Depth) return;
        if (pdf.Has(node, "/Names"))
        {
            var pairs = pdf.Get(node, "/Names");
            for (int i = 0; i + 1 < pdf.Count(pairs); i += 2) found.Add((pdf.Utf8(pdf.Item(pairs, i)), pdf.Item(pairs, i + 1)));
        }
        if (!pdf.Has(node, "/Kids")) return;
        var kids = pdf.Get(node, "/Kids");
        for (int i = 0; i < pdf.Count(kids) && found.Count < Most; i++) Tree(pdf, pdf.Item(kids, i), found, depth + 1);
    }

    private static List<(string Name, uint Spec)> Embedded(Qpdf pdf)
    {
        var found = new List<(string, uint)>();
        if (pdf.Has(pdf.Root, "/Names") && pdf.Has(pdf.Get(pdf.Root, "/Names"), "/EmbeddedFiles"))
            Tree(pdf, pdf.Get(pdf.Get(pdf.Root, "/Names"), "/EmbeddedFiles"), found, 0);
        return found;
    }

    private static uint Content(Qpdf pdf, uint spec)
    {
        if (!pdf.Has(spec, "/EF")) return 0;
        var files = pdf.Get(spec, "/EF");
        var key = pdf.Has(files, "/UF") ? "/UF" : "/F";
        if (!pdf.Has(files, key)) return 0;
        var stream = pdf.Get(files, key);
        return pdf.IsStream(stream) ? stream : 0;
    }

    public static IReadOnlyList<Attachment> Attachments(Qpdf pdf) => Embedded(pdf).Select(entry =>
    {
        long size = 0;
        if (Content(pdf, entry.Spec) is var stream and not 0)
        {
            var dictionary = pdf.StreamDictionary(stream);
            if (pdf.Has(dictionary, "/Params") && pdf.Has(pdf.Get(dictionary, "/Params"), "/Size"))
                size = pdf.Int(pdf.Get(pdf.Get(dictionary, "/Params"), "/Size"));
        }
        return new Attachment(entry.Name, pdf.Has(entry.Spec, "/Desc") ? pdf.Utf8(pdf.Get(entry.Spec, "/Desc")) : "", size);
    }).ToArray();

    /// <returns>The attached file's content, or null when there is no such attachment.</returns>
    public static byte[]? AttachmentData(Qpdf pdf, string name)
    {
        foreach (var (found, spec) in Embedded(pdf))
            if (found == name && Content(pdf, spec) is var stream and not 0)
                return pdf.StreamData(stream);
        return null;
    }

    public static void WriteAttachments(Qpdf pdf, IReadOnlyList<Attachment> attachments)
    {
        var existing = new Dictionary<string, uint>(StringComparer.Ordinal);
        foreach (var (name, spec) in Embedded(pdf)) existing.TryAdd(name, spec);
        var specs = new SortedDictionary<string, uint>(StringComparer.Ordinal);
        foreach (var file in attachments)
        {
            if (file.Source is not null) specs[file.Name] = NewFile(pdf, file);
            else if (existing.TryGetValue(file.Name, out var kept))
            {
                if (file.Description.Length > 0) pdf.Set(kept, "/Desc", pdf.NewText(file.Description));
                else pdf.Remove(kept, "/Desc");
                specs[file.Name] = kept;
            }
        }

        // A list of associated files would keep a removed one in the document.
        if (pdf.Has(pdf.Root, "/AF"))
        {
            var kept = specs.Values.Select(pdf.Id).ToHashSet();
            var list = pdf.Get(pdf.Root, "/AF");
            var left = pdf.NewArray();
            for (int i = 0; i < pdf.Count(list); i++)
                if (kept.Contains(pdf.Id(pdf.Item(list, i)))) pdf.Append(left, pdf.Item(list, i));
            if (pdf.Count(left) > 0) pdf.Set(pdf.Root, "/AF", left);
            else pdf.Remove(pdf.Root, "/AF");
        }

        if (!pdf.Has(pdf.Root, "/Names"))
        {
            if (specs.Count == 0) return;
            pdf.Set(pdf.Root, "/Names", pdf.Indirect(pdf.NewDictionary()));
        }
        var names = pdf.Get(pdf.Root, "/Names");
        if (specs.Count == 0)
        {
            pdf.Remove(names, "/EmbeddedFiles");
            return;
        }
        var pairs = pdf.NewArray();
        foreach (var (name, spec) in specs)
        {
            pdf.Append(pairs, pdf.NewText(name));
            pdf.Append(pairs, spec);
        }
        var tree = pdf.NewDictionary();
        pdf.Set(tree, "/Names", pairs);
        pdf.Set(names, "/EmbeddedFiles", tree);
    }

    private static uint NewFile(Qpdf pdf, Attachment file)
    {
        var data = File.ReadAllBytes(file.Source!);
        var stream = pdf.NewStream(data);
        var dictionary = pdf.StreamDictionary(stream);
        pdf.Set(dictionary, "/Type", pdf.NewName("/EmbeddedFile"));
        var parameters = pdf.NewDictionary();
        pdf.Set(parameters, "/Size", pdf.NewInt(data.Length));
        pdf.Set(dictionary, "/Params", parameters);
        var content = pdf.Indirect(stream);

        var spec = pdf.NewDictionary();
        pdf.Set(spec, "/Type", pdf.NewName("/Filespec"));
        pdf.Set(spec, "/F", pdf.NewText(file.Name));
        pdf.Set(spec, "/UF", pdf.NewText(file.Name));
        if (file.Description.Length > 0) pdf.Set(spec, "/Desc", pdf.NewText(file.Description));
        var files = pdf.NewDictionary();
        pdf.Set(files, "/F", content);
        pdf.Set(files, "/UF", content);
        pdf.Set(spec, "/EF", files);
        return pdf.Indirect(spec);
    }

    // ---- page labels ----

    public static IReadOnlyList<LabelRange> Labels(Qpdf pdf)
    {
        if (PageLabels.Read(pdf) is not { } labels) return [];
        var ranges = new List<LabelRange>();
        PageLabels.Label? previous = null;
        for (int i = 0; i < labels.Length; i++)
        {
            var label = labels[i];
            if (previous is null || label != previous with { Number = previous.Number + 1 })
                ranges.Add(new LabelRange(i, label.Style.TrimStart('/'), label.Prefix, (int)Math.Clamp(label.Number, 1, int.MaxValue)));
            previous = label;
        }
        return ranges;
    }

    public static void WriteLabels(Qpdf pdf, IReadOnlyList<LabelRange> ranges)
    {
        var usable = ranges.Where(r => r.Start >= 0 && r.Start < pdf.PageCount)
            .GroupBy(r => r.Start).Select(g => g.Last()).OrderBy(r => r.Start).ToList();
        if (usable.Count == 0)
        {
            pdf.Remove(pdf.Root, "/PageLabels");
            return;
        }
        if (usable[0].Start != 0) usable.Insert(0, new LabelRange(0, "D")); // the first page must be covered

        var numbers = pdf.NewArray();
        foreach (var range in usable)
        {
            var entry = pdf.NewDictionary();
            if (range.Style.Length > 0) pdf.Set(entry, "/S", pdf.NewName("/" + range.Style));
            if (range.Prefix.Length > 0) pdf.Set(entry, "/P", pdf.NewText(range.Prefix));
            if (range.Number > 1) pdf.Set(entry, "/St", pdf.NewInt(range.Number));
            pdf.Append(numbers, pdf.NewInt(range.Start));
            pdf.Append(numbers, entry);
        }
        var tree = pdf.NewDictionary();
        pdf.Set(tree, "/Nums", numbers);
        pdf.Set(pdf.Root, "/PageLabels", tree);
    }
}
