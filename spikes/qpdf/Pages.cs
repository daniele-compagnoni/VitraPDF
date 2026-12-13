// What the C API does not do for us: outlines, link targets and form fields
// have to be carried across by hand when pages move between files.
internal sealed record Target(int Page, string[] View);
internal sealed record Entry(string Title, Target? Target, List<Entry> Children);
internal sealed record Input(string Path, int[]? Pages = null, int Rotate = 0);

[Flags]
internal enum Carry { Nothing = 0, Links = 1, Outline = 2, Forms = 4, All = Links | Outline | Forms }

/// <summary>Turns the destinations of one source file into page indexes.</summary>
internal sealed class Destinations
{
    private readonly Qpdf _pdf;
    private readonly Dictionary<int, int> _pageById = [];
    private readonly Dictionary<string, uint> _named = [];

    public Destinations(Qpdf pdf)
    {
        _pdf = pdf;
        for (int i = 0; i < pdf.PageCount; i++) _pageById[pdf.Id(pdf.Page(i))] = i;

        var root = pdf.Root;
        if (pdf.Has(root, "/Dests")) // the PDF 1.1 form is a plain dictionary, looked up on demand
            _oldStyle = pdf.Get(root, "/Dests");
        if (pdf.Has(root, "/Names") && pdf.Has(pdf.Get(root, "/Names"), "/Dests"))
            ReadNameTree(pdf.Get(pdf.Get(root, "/Names"), "/Dests"), 0);
    }

    private readonly uint _oldStyle;

    /// <summary>Target of a link annotation or outline item, from /Dest or a GoTo action.</summary>
    public Target? Of(uint holder)
    {
        if (_pdf.Has(holder, "/Dest")) return Resolve(_pdf.Get(holder, "/Dest"));
        if (!_pdf.Has(holder, "/A")) return null;
        var action = _pdf.Get(holder, "/A");
        return _pdf.Has(action, "/S") && _pdf.Name(_pdf.Get(action, "/S")) == "/GoTo" && _pdf.Has(action, "/D")
            ? Resolve(_pdf.Get(action, "/D"))
            : null;
    }

    private Target? Resolve(uint destination)
    {
        if (_pdf.IsString(destination))
        {
            if (!_named.TryGetValue(_pdf.Utf8(destination), out destination)) return null;
        }
        else if (_pdf.IsName(destination))
        {
            var name = _pdf.Name(destination);
            if (_oldStyle == 0 || !_pdf.Has(_oldStyle, name)) return null;
            destination = _pdf.Get(_oldStyle, name);
        }
        if (_pdf.IsDictionary(destination) && _pdf.Has(destination, "/D")) destination = _pdf.Get(destination, "/D");
        if (!_pdf.IsArray(destination) || _pdf.Count(destination) == 0) return null;
        if (!_pageById.TryGetValue(_pdf.Id(_pdf.Item(destination, 0)), out int page)) return null;
        return new Target(page, Enumerable.Range(1, _pdf.Count(destination) - 1).Select(i => _pdf.Unparse(_pdf.Item(destination, i))).ToArray());
    }

    private void ReadNameTree(uint node, int depth)
    {
        if (depth > 32) return;
        if (_pdf.Has(node, "/Names"))
        {
            var pairs = _pdf.Get(node, "/Names");
            for (int i = 0; i + 1 < _pdf.Count(pairs); i += 2)
                _named[_pdf.Utf8(_pdf.Item(pairs, i))] = _pdf.Item(pairs, i + 1);
        }
        if (_pdf.Has(node, "/Kids"))
        {
            var kids = _pdf.Get(node, "/Kids");
            for (int i = 0; i < _pdf.Count(kids); i++) ReadNameTree(_pdf.Item(kids, i), depth + 1);
        }
    }
}

internal static class Pages
{
    /// <summary>Builds a new file from pages of others: one call covers merge, extract, split and rotate.</summary>
    public static void Combine(IReadOnlyList<Input> inputs, string output, Carry carry = Carry.All, string? password = null)
    {
        using var result = Qpdf.Empty();
        var sources = new List<Qpdf>(); // must stay open until the output is written
        try
        {
            var plan = new List<(Qpdf Source, Input Input, int[] Selected, int Offset)>();
            foreach (var input in inputs)
            {
                var source = Qpdf.Open(input.Path);
                sources.Add(source);
                source.PushInheritedAttributes();
                var selected = input.Pages ?? Enumerable.Range(0, source.PageCount).ToArray();
                plan.Add((source, input, selected, result.PageCount));
                foreach (int index in selected) result.AddPage(source, source.Page(index));
            }

            var outline = new List<Entry>();
            foreach (var (source, input, selected, offset) in plan)
            {
                var moved = new Dictionary<int, int>(); // source page -> output page
                for (int i = 0; i < selected.Length; i++) moved[selected[i]] = offset + i;
                var destinations = new Destinations(source);

                for (int i = 0; i < selected.Length; i++)
                {
                    var page = result.Page(offset + i);
                    if (input.Rotate != 0)
                    {
                        long current = result.Has(page, "/Rotate") ? result.Int(result.Get(page, "/Rotate")) : 0;
                        result.Set(page, "/Rotate", result.NewInt((current + input.Rotate + 360) % 360));
                    }
                    if (carry.HasFlag(Carry.Links)) Relink(source, source.Page(selected[i]), result, page, destinations, moved);
                }

                if (carry.HasFlag(Carry.Outline))
                {
                    var children = Remap(Read(source, destinations), moved);
                    if (inputs.Count > 1)
                        outline.Add(new Entry(System.IO.Path.GetFileNameWithoutExtension(input.Path), new Target(offset, ["/Fit"]), children));
                    else
                        outline.AddRange(children);
                }
            }

            if (outline.Count > 0) Write(result, outline);
            if (carry.HasFlag(Carry.Forms)) RestoreForms(result);
            result.Save(output, password);
        }
        finally
        {
            sources.ForEach(s => s.Dispose());
        }
    }

    private static void Relink(Qpdf source, uint sourcePage, Qpdf result, uint page, Destinations destinations, Dictionary<int, int> moved)
    {
        if (!source.Has(sourcePage, "/Annots")) return;
        var originals = source.Get(sourcePage, "/Annots");
        var copies = result.Get(page, "/Annots");
        for (int i = 0; i < source.Count(originals); i++)
        {
            var original = source.Item(originals, i);
            if (!source.Has(original, "/Subtype") || source.Name(source.Get(original, "/Subtype")) != "/Link") continue;
            var target = destinations.Of(original);
            if (target is null) continue; // web link or other action: leave as copied
            var copy = result.Item(copies, i);
            result.Remove(copy, "/A");
            result.Remove(copy, "/Dest");
            if (moved.TryGetValue(target.Page, out int to)) result.Set(copy, "/Dest", DestinationArray(result, to, target.View));
        }
    }

    private static uint DestinationArray(Qpdf pdf, int page, string[] view)
    {
        var array = pdf.NewArray();
        pdf.Append(array, pdf.Page(page));
        foreach (var part in view) pdf.Append(array, pdf.Parse(part));
        return array;
    }

    public static List<Entry> Read(Qpdf pdf) => Read(pdf, new Destinations(pdf));

    private static List<Entry> Read(Qpdf pdf, Destinations destinations)
    {
        var seen = new HashSet<int>();
        return pdf.Has(pdf.Root, "/Outlines") ? Children(pdf.Get(pdf.Root, "/Outlines")) : [];

        List<Entry> Children(uint parent)
        {
            var list = new List<Entry>();
            for (var key = "/First"; pdf.Has(parent, key); key = "/Next")
            {
                parent = pdf.Get(parent, key);
                if (!pdf.IsDictionary(parent) || !seen.Add(pdf.Id(parent))) break; // guards against loops
                var title = pdf.Has(parent, "/Title") ? pdf.Utf8(pdf.Get(parent, "/Title")) : "";
                list.Add(new Entry(title, destinations.Of(parent), Children(parent)));
            }
            return list;
        }
    }

    private static List<Entry> Remap(List<Entry> entries, Dictionary<int, int> moved)
    {
        var list = new List<Entry>();
        foreach (var entry in entries)
        {
            var children = Remap(entry.Children, moved);
            var target = entry.Target is { } t && moved.TryGetValue(t.Page, out int to) ? t with { Page = to } : null;
            if (target is not null || children.Count > 0) list.Add(entry with { Target = target, Children = children });
        }
        return list;
    }

    public static void Write(Qpdf pdf, List<Entry> entries)
    {
        var root = pdf.NewDictionary();
        pdf.Set(root, "/Type", pdf.NewName("/Outlines"));
        root = pdf.Indirect(root);
        Link(root, entries);
        pdf.Set(pdf.Root, "/Outlines", root);
        pdf.Set(pdf.Root, "/PageMode", pdf.NewName("/UseOutlines"));

        void Link(uint parent, List<Entry> children)
        {
            if (children.Count == 0) return;
            var nodes = children.Select(_ => pdf.Indirect(pdf.NewDictionary())).ToList();
            for (int i = 0; i < nodes.Count; i++)
            {
                var entry = children[i];
                pdf.Set(nodes[i], "/Title", pdf.NewText(entry.Title));
                pdf.Set(nodes[i], "/Parent", parent);
                if (i > 0) pdf.Set(nodes[i], "/Prev", nodes[i - 1]);
                if (i + 1 < nodes.Count) pdf.Set(nodes[i], "/Next", nodes[i + 1]);
                if (entry.Target is { } target) pdf.Set(nodes[i], "/Dest", DestinationArray(pdf, target.Page, target.View));
                Link(nodes[i], entry.Children);
            }
            pdf.Set(parent, "/First", nodes[0]);
            pdf.Set(parent, "/Last", nodes[^1]);
            pdf.Set(parent, "/Count", pdf.NewInt(-nodes.Count)); // negative: collapsed
        }
    }

    // Copying pages brings the field widgets but not the document-level form. Rebuild it from them.
    private static void RestoreForms(Qpdf pdf)
    {
        var fields = pdf.NewArray();
        var seen = new HashSet<int>();
        for (int p = 0; p < pdf.PageCount; p++)
        {
            var page = pdf.Page(p);
            if (!pdf.Has(page, "/Annots")) continue;
            var annotations = pdf.Get(page, "/Annots");
            for (int i = 0; i < pdf.Count(annotations); i++)
            {
                var field = pdf.Item(annotations, i);
                if (!pdf.Has(field, "/Subtype") || pdf.Name(pdf.Get(field, "/Subtype")) != "/Widget") continue;
                for (int depth = 0; depth < 32 && pdf.Has(field, "/Parent"); depth++) field = pdf.Get(field, "/Parent");
                if (seen.Add(pdf.Id(field))) pdf.Append(fields, field);
            }
        }
        if (seen.Count == 0) return;
        var form = pdf.NewDictionary();
        pdf.Set(form, "/Fields", fields);
        pdf.Set(form, "/NeedAppearances", pdf.Parse("true"));
        pdf.Set(pdf.Root, "/AcroForm", pdf.Indirect(form));
    }
}
