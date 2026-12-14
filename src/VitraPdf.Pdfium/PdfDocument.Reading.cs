using System.Text;
using VitraPdf.Core;

namespace VitraPdf.Pdfium;

/// <summary>Text, search, links and outline.</summary>
public sealed unsafe partial class PdfDocument
{
    private const int Unit = 1_000_000; // page fractions are asked of PDFium in millionths
    private const int OutlineLimit = 20_000, LinkLimit = 5_000, MostWords = 200_000; // characters of one page

    public PageText GetText(int index)
    {
        var page = LoadPage(index);
        if (page == 0) return PageText.Empty;
        var text = Native.FPDFText_LoadPage(page);
        if (text == 0) return PageText.Empty;
        try
        {
            int count = Math.Max(Native.FPDFText_CountChars(text), 0);
            var chars = new int[count];
            var boxes = new NormRect[count];
            for (int i = 0; i < count; i++)
            {
                chars[i] = (int)Native.FPDFText_GetUnicode(text, i);
                Native.RectF box;
                if (Native.FPDFText_GetLooseCharBox(text, i, &box) != 0 && box.Right > box.Left)
                    boxes[i] = Area(page, box.Left, box.Top, box.Right, box.Bottom);
            }
            return new PageText(chars, boxes);
        }
        finally
        {
            Native.FPDFText_ClosePage(text);
        }
    }

    /// <summary>A page's words alone, for the library's index.</summary>
    public string GetWords(int index)
    {
        var page = LoadPage(index);
        if (page == 0) return "";
        var text = Native.FPDFText_LoadPage(page);
        if (text == 0) return "";
        try
        {
            var codes = new int[Math.Clamp(Native.FPDFText_CountChars(text), 0, MostWords)];
            for (int i = 0; i < codes.Length; i++) codes[i] = (int)Native.FPDFText_GetUnicode(text, i);
            return PageWords.Clean(codes);
        }
        finally
        {
            Native.FPDFText_ClosePage(text);
        }
    }

    /// <summary>An entry of the information dictionary, such as Title; empty when there is none.</summary>
    public string GetInfo(string key)
    {
        uint bytes = Native.FPDF_GetMetaText(_document, key, null, 0);
        if (bytes <= 2 || bytes > 8192) return "";
        var buffer = new char[bytes / 2];
        fixed (char* pointer = buffer) Native.FPDF_GetMetaText(_document, key, pointer, bytes);
        return new string(buffer, 0, buffer.Length - 1).Trim();
    }

    public IReadOnlyList<SearchHit> Search(int index,string query, bool matchCase, bool wholeWord, int limit)
    {
        var hits = new List<SearchHit>();
        var page = LoadPage(index);
        if (page == 0 || query.Length == 0) return hits;
        var text = Native.FPDFText_LoadPage(page);
        if (text == 0) return hits;
        try
        {
            var search = Native.FPDFText_FindStart(text, query, (matchCase ? 1u : 0) | (wholeWord ? 2u : 0), 0);
            if (search == 0) return hits;
            while (hits.Count < limit && Native.FPDFText_FindNext(search) != 0)
            {
                int start = Native.FPDFText_GetSchResultIndex(search), length = Native.FPDFText_GetSchCount(search);
                var areas = new NormRect[Math.Max(Native.FPDFText_CountRects(text, start, length), 0)];
                for (int i = 0; i < areas.Length; i++)
                {
                    double left, top, right, bottom;
                    if (Native.FPDFText_GetRect(text, i, &left, &top, &right, &bottom) != 0) areas[i] = Area(page, left, top, right, bottom);
                }
                hits.Add(new SearchHit(index, start, length, Snippet(text, start, length), areas));
            }
            Native.FPDFText_FindClose(search);
            return hits;
        }
        finally
        {
            Native.FPDFText_ClosePage(text);
        }
    }

    public IReadOnlyList<PageLink> GetLinks(int index)
    {
        var links = new List<PageLink>();
        var page = LoadPage(index);
        if (page == 0) return links;

        // Finding where a destination is loads its page, and that can close this one.
        // So everything is read from this page first, and destinations are looked up afterwards.
        var found = new List<(NormRect Area, nint Dest, string? Uri)>();
        int position = 0;
        nint link;
        while (found.Count < LinkLimit && Native.FPDFLink_Enumerate(page, &position, &link) != 0)
        {
            Native.RectF box;
            if (Native.FPDFLink_GetAnnotRect(link, &box) == 0) continue;
            var area = Area(page, box.Left, box.Top, box.Right, box.Bottom);

            var dest = Native.FPDFLink_GetDest(_document, link);
            var action = dest == 0 ? Native.FPDFLink_GetAction(link) : 0;
            var type = action == 0 ? 0 : Native.FPDFAction_GetType(action);
            if (type == Native.ActionGoTo) dest = Native.FPDFAction_GetDest(_document, action);

            if (dest != 0) found.Add((area, dest, null));
            else if (type == Native.ActionUri && UriOf(action) is { } uri) found.Add((area, 0, uri));
            // Launching programs and opening other files from a link are deliberately not offered.
        }

        foreach (var (area, dest, uri) in found)
        {
            if (uri is not null) links.Add(new PageLink(area, -1, 0, uri));
            else if (Target(dest) is { } target) links.Add(new PageLink(area, target.Page, target.Top, null));
        }
        return links;
    }

    public IReadOnlyList<OutlineEntry> GetOutline()
    {
        var entries = new List<OutlineEntry>();
        var seen = new HashSet<nint>(); // a damaged file can loop
        var pending = new Stack<(nint Bookmark, int Depth)>();
        Push(Native.FPDFBookmark_GetFirstChild(_document, 0), 0);

        while (pending.Count > 0 && entries.Count < OutlineLimit)
        {
            var (bookmark, depth) = pending.Pop();
            var dest = Native.FPDFBookmark_GetDest(_document, bookmark);
            if (dest == 0 && Native.FPDFBookmark_GetAction(bookmark) is var action && action != 0
                && Native.FPDFAction_GetType(action) == Native.ActionGoTo)
                dest = Native.FPDFAction_GetDest(_document, action);
            var target = dest == 0 ? null : Target(dest);
            entries.Add(new OutlineEntry(TitleOf(bookmark), depth, target?.Page ?? -1, target?.Top ?? 0));

            // The sibling goes underneath, so the children come first.
            Push(Native.FPDFBookmark_GetNextSibling(_document, bookmark), depth);
            if (depth < 32) Push(Native.FPDFBookmark_GetFirstChild(_document, bookmark), depth + 1);
        }
        return entries;

        void Push(nint bookmark, int depth)
        {
            if (bookmark != 0 && seen.Add(bookmark)) pending.Push((bookmark, depth));
        }
    }

    private (int Page, float Top)? Target(nint dest)
    {
        int page = Native.FPDFDest_GetDestPageIndex(_document, dest);
        if (page < 0 || page >= PageCount) return null;

        int hasX, hasY, hasZoom;
        float x, y, zoom, top = 0;
        if (Native.FPDFDest_GetLocationInPage(dest, &hasX, &hasY, &hasZoom, &x, &y, &zoom) != 0 && hasY != 0)
        {
            var target = LoadPage(page);
            if (target != 0) top = Math.Clamp(Area(target, 0, y, 0, y).Top, 0, 1);
        }
        return (page, top);
    }

    /// <summary>Converts from PDF page coordinates, allowing for the page's crop box and rotation.</summary>
    private static NormRect Area(nint page, double left, double top, double right, double bottom)
    {
        int x1, y1, x2, y2;
        Native.FPDF_PageToDevice(page, 0, 0, Unit, Unit, 0, left, top, &x1, &y1);
        Native.FPDF_PageToDevice(page, 0, 0, Unit, Unit, 0, right, bottom, &x2, &y2);
        return new NormRect(Math.Min(x1, x2) / (float)Unit, Math.Min(y1, y2) / (float)Unit,
            Math.Max(x1, x2) / (float)Unit, Math.Max(y1, y2) / (float)Unit);
    }

    private static string Snippet(nint text, int start, int length)
    {
        int count = Native.FPDFText_CountChars(text);
        var snippet = new StringBuilder();
        for (int i = Math.Max(start - 30, 0); i < Math.Min(start + length + 40, count); i++)
        {
            int code = (int)Native.FPDFText_GetUnicode(text, i);
            if (code is '\r' or '\n' or '\t') code = ' ';
            if (code != 0 && code != 0xFFFE && Rune.IsValid(code) && !(code == ' ' && snippet.Length > 0 && snippet[^1] == ' '))
                snippet.Append(new Rune(code).ToString());
        }
        return snippet.ToString().Trim();
    }

    private static string TitleOf(nint bookmark)
    {
        uint bytes = Native.FPDFBookmark_GetTitle(bookmark, null, 0);
        if (bytes <= 2 || bytes > 4096) return "";
        var buffer = new char[bytes / 2];
        fixed (char* pointer = buffer) Native.FPDFBookmark_GetTitle(bookmark, pointer, bytes);
        return new string(buffer, 0, buffer.Length - 1);
    }

    private string? UriOf(nint action)
    {
        uint bytes = Native.FPDFAction_GetURIPath(_document, action, null, 0);
        if (bytes <= 1 || bytes > 4096) return null;
        var buffer = new byte[bytes];
        fixed (byte* pointer = buffer) Native.FPDFAction_GetURIPath(_document, action, pointer, bytes);
        return Encoding.UTF8.GetString(buffer, 0, buffer.Length - 1);
    }
}
