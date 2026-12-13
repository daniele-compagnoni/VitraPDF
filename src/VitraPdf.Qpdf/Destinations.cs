namespace VitraPdf.Qpdf;

/// <param name="View">The rest of the destination, as written: how the page is to be shown.</param>
internal sealed record Target(int Page, string[] View);

/// <summary>Turns the destinations of one document into page indexes. Make it before moving any pages.</summary>
internal sealed class Destinations
{
    private readonly Qpdf _pdf;
    private readonly Dictionary<int, int> _pageById = [];
    private readonly Dictionary<string, uint> _named = [];
    private readonly uint _oldStyle;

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

    /// <summary>Target of a link annotation or outline item, from /Dest or a GoTo action.</summary>
    public Target? Of(uint holder)
    {
        if (_pdf.Has(holder, "/Dest")) return Resolve(_pdf.Get(holder, "/Dest"));
        return _pdf.Has(holder, "/A") ? OfAction(_pdf.Get(holder, "/A")) : null;
    }

    public Target? OfAction(uint action) =>
        _pdf.Has(action, "/S") && _pdf.Name(_pdf.Get(action, "/S")) == "/GoTo" && _pdf.Has(action, "/D")
            ? Resolve(_pdf.Get(action, "/D"))
            : null;

    public Target? Resolve(uint destination)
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
        if (_pdf.Count(destination) == 0) return null;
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
